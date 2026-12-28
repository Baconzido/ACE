using System.Text.RegularExpressions;
using Ace.Domain;
using Ace.Ports;

namespace Ace.Services;

/// <summary>Gerencia busca, download paralelo e substituição atômica de episódios TDL por versões PT nativas.</summary>
public sealed class SubstituicaoPtService
{
    private static readonly Regex RePadraoPt = new(
        @"(?i)\b(pt[-_]?br|portugu[eê]s|legendado|multi[-_]?sub)\b|\[pt[-_]?br\]|\[legendado\]",
        RegexOptions.Compiled);

    private static readonly TimeSpan TimeoutLockManual = TimeSpan.FromSeconds(15);

    private readonly IRepositoryPort _repo;
    private readonly IFileSystemPort _fs;
    private readonly Action<string>? _log;
    private readonly SemaphoreSlim? _cicloLock;
    private IIndexerPort _indexer;
    private IDownloaderPort _downloader;
    private string _libraryDir;
    private string? _tempDownloadsDir;

    public SubstituicaoPtService(
        IRepositoryPort repo,
        IIndexerPort indexer,
        IDownloaderPort downloader,
        IFileSystemPort fileSystem,
        string libraryDir,
        string? tempDownloadsDir = null,
        Action<string>? log = null,
        SemaphoreSlim? cicloLock = null)
    {
        _repo = repo;
        _indexer = indexer;
        _downloader = downloader;
        _fs = fileSystem;
        _libraryDir = libraryDir;
        _tempDownloadsDir = tempDownloadsDir;
        _log = log;
        _cicloLock = cicloLock;
    }

    public void DefinirLibraryDir(string novoDir) => _libraryDir = Path.GetFullPath(novoDir);

    public void DefinirTempDownloadsDir(string? novoDir) => _tempDownloadsDir = novoDir;

    public void DefinirDownloader(IDownloaderPort downloader) => _downloader = downloader;

    public void DefinirIndexer(IIndexerPort indexer) => _indexer = indexer;

    public bool EstaEmSubstituicao(string episodeId)
    {
        var ep = _repo.ObterEpisodio(episodeId);
        return ep is { EmSubstituicao: true } && !string.IsNullOrWhiteSpace(ep.SubstituicaoTorrentHash);
    }

    public async Task<(ReleaseCandidate? Candidato, string? Erro)> BuscarReleasePtAsync(
        string episodeId,
        CancellationToken ct = default)
    {
        var ep = _repo.ObterEpisodio(episodeId);
        if (ep is null)
        {
            return (null, "Episódio não encontrado no banco de dados.");
        }

        var obra = _repo.ObterObra(ep.AnilistId);
        var canonical = obra?.CanonicalTitle ?? $"Anime {ep.AnilistId}";
        var aliases = _repo.ObterAliases(ep.AnilistId);
        var profile = obra?.Profile ?? new SearchProfile();

        var candidatos = new List<ReleaseCandidate>();
        string[] termos = [$"{canonical} pt-br", $"{canonical} legendado", $"{canonical} portugues", canonical];
        foreach (var termo in termos)
        {
            ct.ThrowIfCancellationRequested();
            var encontrados = await _indexer.BuscarPorTermoAsync(termo, 50, ct).ConfigureAwait(false);
            candidatos = SeletorReleasesService.AcumularCandidatosUnicos(
                candidatos,
                encontrados,
                r => r.HasPtSub || r.HasMultiSub || RePadraoPt.IsMatch(r.RawTitle));
        }

        var (melhor, _) = SeletorReleasesService.RanquearMelhorRelease(
            candidatos, canonical, aliases, ep.EpisodeNumber, profile);
        if (melhor is not null && !string.IsNullOrWhiteSpace(melhor.MagnetUrl))
        {
            return (melhor, null);
        }

        return (null, "Nenhum release com legenda em português foi encontrado para este episódio.");
    }

    public Task<TrackedEpisode?> IniciarSubstituicaoAsync(
        string episodeId,
        ReleaseCandidate release,
        CancellationToken ct = default) =>
        ConfirmarSubstituicaoAsync(episodeId, release, ct);

    public Task<TrackedEpisode?> ConfirmarSubstituicaoAsync(
        string episodeId,
        ReleaseCandidate release,
        CancellationToken ct = default) =>
        ExecutarForaDoCicloAsync(() => ConfirmarSubstituicaoCoreAsync(episodeId, release, ct), ct);

    public Task<TrackedEpisode?> CancelarSubstituicaoAsync(
        string episodeId,
        CancellationToken ct = default) =>
        ExecutarForaDoCicloAsync(() => CancelarSubstituicaoCoreAsync(episodeId, ct), ct);

    /// <summary>Serializa ações do usuário com o ciclo, que pode regravar o episódio após o próprio I/O.</summary>
    private async Task<TrackedEpisode?> ExecutarForaDoCicloAsync(
        Func<Task<TrackedEpisode?>> acao,
        CancellationToken ct)
    {
        if (_cicloLock is null)
        {
            return await acao().ConfigureAwait(false);
        }
        if (!await _cicloLock.WaitAsync(TimeoutLockManual, ct).ConfigureAwait(false))
        {
            throw new InvalidOperationException("Aguarde a conclusão do ciclo atual antes de alterar a substituição PT-BR.");
        }
        try
        {
            return await acao().ConfigureAwait(false);
        }
        finally
        {
            _cicloLock.Release();
        }
    }

    /// <summary>Aplica a mudança sobre o episódio vigente, e não sobre a cópia lida antes do I/O.</summary>
    private TrackedEpisode? SalvarSobreVigente(string episodeId, Func<TrackedEpisode, TrackedEpisode> alterar)
    {
        var vigente = _repo.ObterEpisodio(episodeId);
        if (vigente is null)
        {
            return null;
        }
        var alterado = alterar(vigente);
        _repo.SalvarEpisodio(alterado);
        return alterado;
    }

    private async Task<TrackedEpisode?> ConfirmarSubstituicaoCoreAsync(
        string episodeId,
        ReleaseCandidate release,
        CancellationToken ct)
    {
        var ep = _repo.ObterEpisodio(episodeId);
        if (ep is null)
        {
            return null;
        }

        var obra = _repo.ObterObra(ep.AnilistId);
        var canonical = obra?.CanonicalTitle ?? $"Anime {ep.AnilistId}";
        var pastaTemp = CaminhosPipeline.ObterPastaTempDownloads(_libraryDir, canonical, _tempDownloadsDir);
        _fs.GarantirDiretorio(pastaTemp);

        var infoHash = await _downloader.AdicionarTorrentAsync(release.MagnetUrl, pastaTemp, null, ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(infoHash))
        {
            return SalvarSobreVigente(episodeId, vigente =>
                vigente.ComSubstituicaoPt(false) with { ErrorMessage = "Falha ao adicionar torrent PT." });
        }

        var novoHash = infoHash.Trim();
        return SalvarSobreVigente(episodeId, vigente =>
            string.Equals(novoHash, vigente.TorrentHash?.Trim(), StringComparison.OrdinalIgnoreCase)
                ? vigente.ComSubstituicaoPt(false) with
                {
                    ErrorMessage = "O release selecionado corresponde ao mesmo torrent já ativo no episódio.",
                }
                : vigente.ComSubstituicaoPt(true, novoHash) with { ErrorMessage = null });
    }

    private async Task<TrackedEpisode?> CancelarSubstituicaoCoreAsync(
        string episodeId,
        CancellationToken ct)
    {
        var ep = _repo.ObterEpisodio(episodeId);
        if (ep is null)
        {
            return null;
        }

        var subHash = ep.SubstituicaoTorrentHash?.Trim();
        if (!string.IsNullOrWhiteSpace(subHash)
            && !string.Equals(subHash, ep.TorrentHash?.Trim(), StringComparison.OrdinalIgnoreCase)
            && !HashCompartilhadoPorOutroEpisodio(episodeId, subHash))
        {
            try
            {
                await _downloader.RemoverTorrentAsync(subHash, apagarDados: true, ct).ConfigureAwait(false);
            }
            catch
            {
                // Não bloqueia cancelamento caso o qBittorrent esteja offline.
            }
        }

        return SalvarSobreVigente(episodeId, vigente => vigente.ComSubstituicaoPt(false));
    }

    /// <summary>Conclui a troca; chamado de dentro do ciclo, que já detém o lock, e por isso não o readquire.</summary>
    public async Task<TrackedEpisode?> FinalizarSubstituicaoAsync(
        string episodeId,
        string novoVideoPath,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(novoVideoPath)
            || !_fs.ArquivoExiste(novoVideoPath)
            || _fs.ObterTamanhoArquivo(novoVideoPath) <= 0)
        {
            return await CancelarSubstituicaoCoreAsync(episodeId, ct).ConfigureAwait(false);
        }

        var ep = _repo.ObterEpisodio(episodeId);
        if (ep is null)
        {
            return null;
        }

        var obra = _repo.ObterObra(ep.AnilistId);
        var canonical = obra?.CanonicalTitle ?? $"Anime {ep.AnilistId}";
        var pastaDestino = Path.Combine(_libraryDir, CaminhosPipeline.SanitizarNomePasta(canonical));
        _fs.GarantirDiretorio(pastaDestino);
        var destinoFinal = Path.Combine(pastaDestino, Path.GetFileName(novoVideoPath));

        try
        {
            if (!_fs.CriarHardlinkOuCopiar(novoVideoPath, destinoFinal)
                || !_fs.ArquivoExiste(destinoFinal)
                || _fs.ObterTamanhoArquivo(destinoFinal) <= 0)
            {
                return await CancelarSubstituicaoCoreAsync(episodeId, ct).ConfigureAwait(false);
            }
        }
        catch
        {
            return await CancelarSubstituicaoCoreAsync(episodeId, ct).ConfigureAwait(false);
        }

        var arquivoAntigo = ep.ProcessedFilePath;
        if (!string.IsNullOrWhiteSpace(arquivoAntigo)
            && _fs.ArquivoExiste(arquivoAntigo)
            && !string.Equals(Path.GetFullPath(arquivoAntigo), Path.GetFullPath(destinoFinal), StringComparison.OrdinalIgnoreCase)
            && CaminhosPipeline.PodeModificarArquivoBiblioteca(arquivoAntigo, ep.RawFilePath, _libraryDir, _tempDownloadsDir).PodeModificar)
        {
            try { _fs.RemoverArquivo(arquivoAntigo); }
            catch { /* Mantém sucesso caso arquivo antigo esteja aberto no player. */ }
        }

        var hashAntigo = ep.TorrentHash?.Trim();
        var hashPromovido = !string.IsNullOrWhiteSpace(ep.SubstituicaoTorrentHash)
            ? ep.SubstituicaoTorrentHash.Trim()
            : hashAntigo;

        if (!string.IsNullOrWhiteSpace(hashAntigo)
            && !string.Equals(hashAntigo, hashPromovido, StringComparison.OrdinalIgnoreCase)
            && !HashCompartilhadoPorOutroEpisodioAtivo(episodeId, hashAntigo))
        {
            try
            {
                await _downloader.RemoverTorrentAsync(hashAntigo, apagarDados: true, ct).ConfigureAwait(false);
            }
            catch
            {
                // Ignora falha transitória na limpeza do torrent antigo após troca concluída.
            }
        }

        var epFinal = ep with
        {
            TorrentHash = hashPromovido,
            RawFilePath = novoVideoPath,
            ProcessedFilePath = destinoFinal,
            FonteLegenda = "ORIGINAL_PT",
            EmSubstituicao = false,
            SubstituicaoTorrentHash = null,
            Status = ep.IsWatched ? EpisodeStatus.Assistido : EpisodeStatus.ProntoParaAssistir,
            ErrorMessage = null,
        };
        return PersistenciaEpisodioHelper.SalvarPosIoPreservandoEstado(_repo, epFinal);
    }

    public async Task<List<TrackedEpisode>> ProcessarSubstituicoesAtivasAsync(CancellationToken ct = default)
    {
        var concluidos = new List<TrackedEpisode>();
        foreach (var ep in _repo.ListarEpisodios().Where(e => e.EmSubstituicao))
        {
            var subHash = ep.SubstituicaoTorrentHash?.Trim();
            if (string.IsNullOrWhiteSpace(subHash)
                || string.Equals(subHash, ep.TorrentHash?.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                _log?.Invoke($"[AVISO] Cura defensiva: limpando EmSubstituicao sem hash PT distinto em {ep.EpisodeId}.");
                SalvarSobreVigente(ep.EpisodeId, vigente => vigente.ComSubstituicaoPt(false));
                continue;
            }

            var obra = _repo.ObterObra(ep.AnilistId);
            var seasonNum = CoordenadorBatchesService.ObterTemporadaObra(_repo, obra);
            var recapPolicy = obra?.Profile.RecapPolicy ?? RecapPolicy.Ignorar;
            if (!await _downloader.EstaConcluidoParaProcessamentoAsync(subHash, ep.EpisodeNumber, ct).ConfigureAwait(false))
            {
                continue;
            }

            var arquivoNovo = await _downloader.ObterArquivoEpisodioAsync(
                subHash, ep.EpisodeNumber, seasonNum, ct, recapPolicy).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(arquivoNovo) || !_fs.ArquivoExiste(arquivoNovo))
            {
                continue;
            }

            var finalizado = await FinalizarSubstituicaoAsync(ep.EpisodeId, arquivoNovo, ct).ConfigureAwait(false);
            if (finalizado is { EmSubstituicao: false, FonteLegenda: "ORIGINAL_PT" }
                && string.Equals(finalizado.TorrentHash, subHash, StringComparison.OrdinalIgnoreCase))
            {
                concluidos.Add(finalizado);
            }
        }
        return concluidos;
    }

    private bool HashCompartilhadoPorOutroEpisodio(string episodeId, string torrentHash)
    {
        var norm = torrentHash.Trim();
        if (string.IsNullOrEmpty(norm)) { return false; }
        return _repo.ListarEpisodios().Any(outro =>
            outro.EpisodeId != episodeId
            && (string.Equals(outro.TorrentHash?.Trim(), norm, StringComparison.OrdinalIgnoreCase)
                || string.Equals(outro.SubstituicaoTorrentHash?.Trim(), norm, StringComparison.OrdinalIgnoreCase)));
    }

    private bool HashCompartilhadoPorOutroEpisodioAtivo(string episodeId, string torrentHash)
    {
        var norm = torrentHash.Trim();
        if (string.IsNullOrEmpty(norm)) { return false; }
        return _repo.ListarEpisodios().Any(outro =>
            outro.EpisodeId != episodeId
            && (!outro.IsWatched
                || (!string.IsNullOrWhiteSpace(outro.ProcessedFilePath)
                    && CaminhosPipeline.EstaEmPastaTempDownloads(outro.ProcessedFilePath, _libraryDir, _tempDownloadsDir)))
            && (string.Equals(outro.TorrentHash?.Trim(), norm, StringComparison.OrdinalIgnoreCase)
                || string.Equals(outro.SubstituicaoTorrentHash?.Trim(), norm, StringComparison.OrdinalIgnoreCase)));
    }
}
