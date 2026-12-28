using Ace.Domain;
using Ace.Ports;

namespace Ace.Services;

/// <summary>Reconcilia pacotes Batch locais ou no qBittorrent criando hardlinks/legendas sem tocar em seeds.</summary>
public sealed partial class ReconciliadorBatchLocalService
{
    private static readonly TimeSpan TimeoutLockManual = TimeSpan.FromSeconds(15);

    private readonly IRepositoryPort _repo;
    private readonly IFileSystemPort _fs;
    private readonly ProcessadorLegendasService _processador;
    private readonly SemaphoreSlim? _cicloLock;
    private IDownloaderPort _downloader;
    private IPostProcessorPort _postProcessor;
    private string _libraryDir;
    private string? _tempDownloadsDir;

    public ReconciliadorBatchLocalService(
        IRepositoryPort repo,
        IDownloaderPort downloader,
        IPostProcessorPort postProcessor,
        IFileSystemPort fileSystem,
        string libraryDir,
        string? tempDownloadsDir = null,
        SemaphoreSlim? cicloLock = null)
    {
        _repo = repo;
        _downloader = downloader;
        _postProcessor = postProcessor;
        _fs = fileSystem;
        _libraryDir = libraryDir;
        _tempDownloadsDir = tempDownloadsDir;
        _cicloLock = cicloLock;
        _processador = new ProcessadorLegendasService(_repo, _postProcessor, _fs, _libraryDir);
    }

    public void DefinirLibraryDir(string novoDir)
    {
        _libraryDir = novoDir;
        _processador.DefinirLibraryDir(novoDir);
    }

    public void DefinirTempDownloadsDir(string? novoDir) => _tempDownloadsDir = novoDir;

    public void DefinirDownloader(IDownloaderPort downloader) => _downloader = downloader;

    public void DefinirPostProcessor(IPostProcessorPort postProcessor)
    {
        _postProcessor = postProcessor;
        _processador.DefinirPostProcessor(postProcessor);
    }

    public async Task<ResultadoReconciliacaoBatch> ReconciliarObraAsync(
        int anilistId,
        string? pastaExtra = null,
        CancellationToken ct = default)
    {
        var adquiriu = false;
        if (_cicloLock is not null)
        {
            adquiriu = await _cicloLock.WaitAsync(TimeoutLockManual, ct).ConfigureAwait(false);
            if (!adquiriu)
            {
                return new ResultadoReconciliacaoBatch(
                    anilistId,
                    Mensagem: "Aguarde a conclusão do ciclo atual antes de reconciliar o Batch.");
            }
        }

        try
        {
            var obra = _repo.ObterObra(anilistId);
            if (obra is null)
            {
                return new ResultadoReconciliacaoBatch(anilistId, Mensagem: "Obra não encontrada na Watchlist.");
            }

            var seasonNum = CoordenadorBatchesService.ObterTemporadaObra(_repo, obra);
            var mapaBatch = await ColetarMapaBatchLocalAsync(
                anilistId, obra.CanonicalTitle, seasonNum, obra.Profile, pastaExtra, ct).ConfigureAwait(false);
            if (mapaBatch.Count == 0)
            {
                return new ResultadoReconciliacaoBatch(
                    anilistId,
                    Mensagem: "Nenhum pacote Batch local concluído encontrado em _temp_downloads ou qBittorrent.");
            }

            var corrigidos = 0;
            var atualizadosPt = 0;
            var vinculados = 0;

            foreach (var ep in _repo.ListarEpisodios(anilistId).OrderBy(e => e.EpisodeNumber))
            {
                ct.ThrowIfCancellationRequested();
                if (!mapaBatch.TryGetValue(ep.EpisodeNumber, out var par))
                {
                    continue;
                }
                if (!Formatadores.EpisodioLiberadoParaBusca(ep.AiringAtUtc))
                {
                    continue;
                }

                var acao = await ReconciliarEpisodioComBatchAsync(ep, par.Entry, par.Hash, ct).ConfigureAwait(false);
                switch (acao)
                {
                    case "corrigido": corrigidos++; break;
                    case "atualizado_pt": atualizadosPt++; break;
                    case "vinculado": vinculados++; break;
                }
            }

            var total = corrigidos + atualizadosPt + vinculados;
            var msg = total == 0
                ? $"Batch verificado ({mapaBatch.Count} arquivo(s)): nenhuma inconsistência pendente."
                : $"Batch reconciliado ({mapaBatch.Count} arq.): {corrigidos} corrigido(s), {atualizadosPt} TDL->PT, {vinculados} vinculado(s).";

            return new ResultadoReconciliacaoBatch(anilistId, mapaBatch.Count, corrigidos, atualizadosPt, vinculados, msg);
        }
        finally
        {
            if (adquiriu) { _cicloLock!.Release(); }
        }
    }

    private async Task<string?> ReconciliarEpisodioComBatchAsync(
        TrackedEpisode ep,
        TorrentFileEntry entryBatch,
        string? thBatch,
        CancellationToken ct)
    {
        var novoRaw = entryBatch.FullPath;
        var ehErrado = ApontaParaEpisodioErrado(ep);
        var temProcValido = !string.IsNullOrWhiteSpace(ep.ProcessedFilePath) && _fs.ArquivoExiste(ep.ProcessedFilePath);
        var mesmoRaw = !string.IsNullOrWhiteSpace(ep.RawFilePath)
            && string.Equals(Path.GetFullPath(ep.RawFilePath), Path.GetFullPath(novoRaw), StringComparison.OrdinalIgnoreCase);
        var ehTdlSubstituivel = !ehErrado
            && temProcValido
            && string.Equals(ep.FonteLegenda, "TDL", StringComparison.OrdinalIgnoreCase)
            && !mesmoRaw;
        var ehPendente = !ehErrado && !temProcValido && !ep.IsWatched;

        if (!(ehErrado || ehTdlSubstituivel || ehPendente))
        {
            if (temProcValido && mesmoRaw && !_fs.ArquivosCompartilhamInode(ep.RawFilePath!, ep.ProcessedFilePath!))
            {
                TentarDeduplicarExistente(ep, novoRaw);
            }
            return null;
        }

        var epPrep = ep with
        {
            Status = EpisodeStatus.TraduzindoLegenda,
            TorrentHash = string.IsNullOrWhiteSpace(thBatch) ? ep.TorrentHash : thBatch,
            RawFilePath = novoRaw,
            ErrorMessage = null,
        };
        var salvoPrep = PersistenciaEpisodioHelper.SalvarPosIoPreservandoEstado(_repo, epPrep);
        if (salvoPrep is null)
        {
            return null;
        }

        var epRes = await _processador.ExecutarAsync(salvoPrep, novoRaw, skipIfTargetExists: true, ct: ct).ConfigureAwait(false);
        if (epRes.Status is not (EpisodeStatus.ProntoParaAssistir or EpisodeStatus.Assistido or EpisodeStatus.EmAndamento)
            || string.IsNullOrWhiteSpace(epRes.ProcessedFilePath))
        {
            return null;
        }

        RemoverAntigoBibliotecaSeguro(ep.ProcessedFilePath, ep.RawFilePath, epRes.ProcessedFilePath);
        if (ehErrado && epRes.IsWatched)
        {
            PersistenciaEpisodioHelper.SalvarPosIoPreservandoEstado(
                _repo,
                epRes with { Status = EpisodeStatus.Assistido, IsWatched = true, PlaybackPositionMs = 0 },
                preservarPosicao: false);
        }

        if (ehErrado) { return "corrigido"; }
        return ehTdlSubstituivel ? "atualizado_pt" : "vinculado";
    }

    private void TentarDeduplicarExistente(TrackedEpisode ep, string novoRaw)
    {
        var proc = ep.ProcessedFilePath;
        var raw = string.IsNullOrWhiteSpace(ep.RawFilePath) ? novoRaw : ep.RawFilePath;
        if (string.IsNullOrWhiteSpace(proc)) { return; }
        if (!CaminhosPipeline.PodeModificarArquivoBiblioteca(proc, raw, _libraryDir, _tempDownloadsDir).PodeModificar)
        {
            return;
        }
        CalculadoraArmazenamentoInode.SubstituirPorHardlinkSeIdentico(_fs, raw, proc);
    }

    private void RemoverAntigoBibliotecaSeguro(string? antigoProc, string? antigoRaw, string novoProc)
    {
        if (string.IsNullOrWhiteSpace(antigoProc) || !_fs.ArquivoExiste(antigoProc)) { return; }
        if (string.Equals(Path.GetFullPath(antigoProc), Path.GetFullPath(novoProc), StringComparison.OrdinalIgnoreCase)) { return; }
        if (CaminhosPipeline.EstaEmPastaTempDownloads(antigoProc, _libraryDir, _tempDownloadsDir)) { return; }
        if (!CaminhosPipeline.PodeModificarArquivoBiblioteca(antigoProc, antigoRaw, _libraryDir, _tempDownloadsDir).PodeModificar) { return; }

        try { _fs.RemoverArquivo(antigoProc); }
        catch { /* Mantém fluxo se o arquivo estiver bloqueado externamente. */ }
    }

    private static bool ApontaParaEpisodioErrado(TrackedEpisode ep)
    {
        foreach (var caminho in new[] { ep.RawFilePath, ep.ProcessedFilePath })
        {
            if (string.IsNullOrWhiteSpace(caminho)) { continue; }
            var extraido = BatchFileResolver.ExtrairEpisodioDeArquivo(caminho);
            if (extraido.HasValue && Math.Abs(extraido.Value - ep.EpisodeNumber) >= 0.001)
            {
                return true;
            }
        }
        return false;
    }
}
