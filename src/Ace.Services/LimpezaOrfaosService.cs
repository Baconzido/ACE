using Ace.Domain;
using Ace.Ports;

namespace Ace.Services;

/// <summary>Diagnostica uso real de disco (deduplicado por inode) e remove apenas sobras seguras.</summary>
public sealed partial class LimpezaOrfaosService
{
    private static readonly HashSet<string> ExtensoesMidiaOrfaos = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mkv", ".mp4", ".avi", ".mov", ".webm", ".srt", ".ass",
    };

    private static readonly HashSet<string> ExtensoesIncompletas = new(StringComparer.OrdinalIgnoreCase)
    {
        ".!qb", ".part", ".tmp",
    };

    private readonly IRepositoryPort _repo;
    private readonly IFileSystemPort _fs;
    private IDownloaderPort? _downloader;
    private string _libraryDir;
    private string? _tempDownloadsDir;

    public LimpezaOrfaosService(
        IRepositoryPort repo,
        IFileSystemPort fileSystem,
        string libraryDir,
        IDownloaderPort? downloader = null,
        string? tempDownloadsDir = null)
    {
        _repo = repo;
        _fs = fileSystem;
        _libraryDir = libraryDir;
        _downloader = downloader;
        _tempDownloadsDir = tempDownloadsDir;
    }

    public void DefinirLibraryDir(string novoDir) => _libraryDir = novoDir;

    public void DefinirTempDownloadsDir(string? novoDir) => _tempDownloadsDir = novoDir;

    public void DefinirDownloader(IDownloaderPort? downloader) => _downloader = downloader;

    public Task<ResultadoLimpezaSobrasDisco> LimparSobrasAsync(
        bool removerTorrentsOrfaos = true,
        CancellationToken ct = default) =>
        LimparSobrasAsync(
            incluirSobrasTemp: true,
            incluirOrfaosBiblioteca: false,
            removerTorrentsOrfaos: removerTorrentsOrfaos,
            ct: ct);

    public async Task<ResultadoLimpezaSobrasDisco> LimparSobrasAsync(
        bool incluirSobrasTemp,
        bool incluirOrfaosBiblioteca,
        bool removerTorrentsOrfaos = true,
        CancellationToken ct = default)
    {
        var raizesTemp = CaminhosPipeline.ListarRaizesTempDownloads(_libraryDir, _tempDownloadsDir);
        var protecao = ColetarProtecaoAtiva();
        var erros = new List<string>();
        var arquivosRemovidos = 0;
        var arquivosBibRemovidos = 0;
        var torrentsRemovidos = 0;
        long bytesLiberados = 0;
        long bytesBibLiberados = 0;
        var pastasRemovidas = 0;
        var episodiosAtualizados = 0;
        var bloqueados = 0;

        if (incluirSobrasTemp)
        {
            if (removerTorrentsOrfaos && _downloader is not null)
            {
                var hashesOrfaos = await IdentificarTorrentsOrfaosAsync(protecao.HashesAtivos, ct).ConfigureAwait(false);
                foreach (var (hash, epIdsAssistidos) in hashesOrfaos)
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        var (liberado, bloqueado) = await LimpezaDownloadsHelper.RemoverTorrentETempSeExclusivoAsync(
                            _repo, _downloader, _fs, hash, rawFilePath: null,
                            _libraryDir, _tempDownloadsDir, ignorarEpisodeIds: epIdsAssistidos, ct: ct)
                            .ConfigureAwait(false);
                        if (liberado && !bloqueado)
                        {
                            torrentsRemovidos++;
                        }
                    }
                    catch (Exception ex)
                    {
                        erros.Add($"Torrent {hash}: {ex.Message}");
                    }
                }
            }

            foreach (var cand in ListarCandidatosSobrasTemp(raizesTemp, protecao))
            {
                ct.ThrowIfCancellationRequested();
                if (!_fs.ArquivoExiste(cand.Caminho))
                {
                    continue;
                }
                var tam = Math.Max(0, _fs.ObterTamanhoArquivo(cand.Caminho));
                if (TentarRemoverArquivo(cand.Caminho, erros, ref bloqueados))
                {
                    arquivosRemovidos++;
                    bytesLiberados += tam;
                    episodiosAtualizados += LimparPonteirosEpisodios(cand.EpisodiosAssistidos);
                }
            }

            pastasRemovidas += RemoverSubpastasVazias(raizesTemp);
        }

        if (incluirOrfaosBiblioteca && !string.IsNullOrWhiteSpace(_libraryDir))
        {
            var (_, _, orfaosBib) = EscanearBiblioteca(_libraryDir, raizesTemp, protecao);
            foreach (var arq in orfaosBib)
            {
                ct.ThrowIfCancellationRequested();
                if (!CaminhosPipeline.EstaDentroDe(arq, _libraryDir)
                    || !ExtensoesMidiaOrfaos.Contains(Path.GetExtension(arq))
                    || !_fs.ArquivoExiste(arq))
                {
                    continue;
                }
                var tam = Math.Max(0, _fs.ObterTamanhoArquivo(arq));
                if (TentarRemoverArquivo(arq, erros, ref bloqueados))
                {
                    arquivosRemovidos++;
                    arquivosBibRemovidos++;
                    bytesLiberados += tam;
                    bytesBibLiberados += tam;
                }
            }
            pastasRemovidas += RemoverSubpastasVazias([_libraryDir]);
        }

        var msg = FormatarMensagemLimpeza(arquivosRemovidos, torrentsRemovidos, bytesLiberados, bloqueados);
        return new ResultadoLimpezaSobrasDisco(
            ArquivosRemovidos: arquivosRemovidos,
            TorrentsRemovidos: torrentsRemovidos,
            BytesLiberados: bytesLiberados,
            PastasVaziasRemovidas: pastasRemovidas,
            Erros: erros,
            EpisodiosAtualizados: episodiosAtualizados,
            Bloqueados: bloqueados,
            Mensagem: msg,
            ArquivosBibliotecaRemovidos: arquivosBibRemovidos,
            BytesBibliotecaLiberados: bytesBibLiberados);
    }

    private int LimparPonteirosEpisodios(IReadOnlyList<TrackedEpisode> episodios)
    {
        var atualizados = 0;
        foreach (var ep in episodios)
        {
            var temBib = !string.IsNullOrWhiteSpace(ep.ProcessedFilePath) && _fs.ArquivoExiste(ep.ProcessedFilePath);
            _repo.LimparArquivoProcessado(ep.EpisodeId, limparRaw: true);
            if (temBib)
            {
                _repo.SalvarEpisodio(ep with { RawFilePath = null, TorrentHash = null });
            }
            atualizados++;
        }
        return atualizados;
    }

    private bool TentarRemoverArquivo(string caminho, List<string> erros, ref int bloqueados)
    {
        try
        {
            _fs.RemoverArquivo(caminho);
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            bloqueados++;
            return false;
        }
        catch (Exception ex)
        {
            erros.Add($"{Path.GetFileName(caminho)}: {ex.Message}");
            return false;
        }
    }

    private int RemoverSubpastasVazias(IReadOnlyList<string> raizes)
    {
        var removidas = 0;
        foreach (var raiz in raizes)
        {
            var subdirs = _fs.ListarSubdiretoriosRecursivo(raiz).OrderByDescending(p => p.Length);
            foreach (var dir in subdirs)
            {
                if (_fs.DiretorioExiste(dir) && _fs.DiretorioEstaVazio(dir))
                {
                    _fs.RemoverDiretorio(dir);
                    removidas++;
                }
            }
        }
        return removidas;
    }

    private static string FormatarMensagemLimpeza(int arquivos, int torrents, long bytes, int bloqueados)
    {
        if (arquivos == 0 && torrents == 0 && bloqueados == 0)
        {
            return "Nenhuma sobra removível foi encontrada.";
        }
        var baseMsg = $"Limpeza concluída: {arquivos} arquivo(s) e {torrents} torrent(s) removido(s) ({Formatadores.FormatarTamanhoBytes(bytes)} liberados).";
        return bloqueados > 0
            ? $"{baseMsg} {bloqueados} arquivo(s) em uso foram ignorados."
            : baseMsg;
    }
}
