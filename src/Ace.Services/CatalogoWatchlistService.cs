using Ace.Domain;
using Ace.Ports;

namespace Ace.Services;

/// <summary>Gerencia grade da temporada, obras acompanhadas e remoção segura da Watchlist.</summary>
public sealed partial class CatalogoWatchlistService
{
    private static readonly TimeSpan TimeoutLockManual = TimeSpan.FromSeconds(15);

    private readonly IRepositoryPort _repo;
    private readonly ISeasonCachePort _seasonCache;
    private readonly IFileSystemPort _fs;
    private readonly SemaphoreSlim? _cicloLock;
    private IMetadataPort _metadata;
    private IDownloaderPort? _downloader;
    private string _libraryDir;
    private string? _tempDownloadsDir;

    public CatalogoWatchlistService(
        IRepositoryPort repo,
        IMetadataPort metadata,
        IFileSystemPort fileSystem,
        ISeasonCachePort? seasonCache = null,
        IDownloaderPort? downloader = null,
        string libraryDir = "",
        string? tempDownloadsDir = null,
        SemaphoreSlim? cicloLock = null)
    {
        _repo = repo;
        _metadata = metadata;
        _fs = fileSystem;
        _seasonCache = seasonCache ?? new SeasonCacheEmMemoria();
        _downloader = downloader;
        _libraryDir = libraryDir;
        _tempDownloadsDir = tempDownloadsDir;
        _cicloLock = cicloLock;
    }

    public void DefinirDownloader(IDownloaderPort? downloader) => _downloader = downloader;

    public void DefinirMetadata(IMetadataPort metadata) => _metadata = metadata;

    public void DefinirLibraryDir(string novoDir) => _libraryDir = novoDir;

    public void DefinirTempDownloadsDir(string? novoDir) => _tempDownloadsDir = novoDir;

    public void DefinirCapasDir(string capasDir) => _seasonCache.DefinirCapasDir(capasDir);

    public IReadOnlyList<SeasonCatalogEntry> CarregarTemporadaCache()
    {
        var seguidos = _repo.ListarObras().Select(o => o.AnilistId).ToHashSet();
        return _seasonCache.Carregar(seguidos);
    }

    public void RegistrarItensCache(IEnumerable<SeasonCatalogEntry> itens) => _seasonCache.Registrar(itens);

    public async Task<List<SeasonCatalogEntry>> SincronizarTemporadaAsync(
        string? season = null,
        int? year = null,
        bool usarCacheSeDisponivel = false,
        CancellationToken ct = default)
    {
        var seguidos = _repo.ListarObras().ToDictionary(o => o.AnilistId);
        var idsSeguidos = seguidos.Keys.ToHashSet();

        if (usarCacheSeDisponivel && !string.IsNullOrWhiteSpace(season) && year.HasValue)
        {
            var emCache = _seasonCache.Carregar(idsSeguidos, season, year);
            if (emCache.Count > 0)
            {
                return [.. emCache];
            }
        }

        var itens = await _metadata.BuscarTemporadaAsync(season, year, ct).ConfigureAwait(false);
        var resultado = new List<SeasonCatalogEntry>(itens.Count);
        var idsSincronizados = new HashSet<int>();

        foreach (var entry in itens)
        {
            idsSincronizados.Add(entry.AnilistId);
            var entryFlag = entry.ComTracked(idsSeguidos.Contains(entry.AnilistId));
            _seasonCache.Registrar([entryFlag]);
            resultado.Add(entryFlag);

            if (seguidos.TryGetValue(entry.AnilistId, out var obraAtual))
            {
                AtualizarMetadadosObraSeNecessario(entry.AnilistId, obraAtual, entryFlag);
                SincronizarEpisodiosCalendario(entry.AnilistId, entryFlag.AiringSchedule, obraAtual.Profile);
            }
        }

        await ReconciliarObrasForaDaTemporadaAsync(seguidos, idsSincronizados, ct).ConfigureAwait(false);
        if (resultado.Count > 0)
        {
            _seasonCache.Salvar(resultado, season, year);
        }
        return resultado;
    }

    public async Task AdicionarAWatchlistAsync(
        int anilistId,
        SearchProfile profile,
        SeasonCatalogEntry? dadosObra = null,
        CancellationToken ct = default)
    {
        var info = dadosObra ?? _seasonCache.Obter(anilistId);
        if (info is null)
        {
            var ident = await _metadata.ObterDetalhesObraAsync(anilistId.ToString(), ct).ConfigureAwait(false);
            var calendario = await _metadata.ObterCalendarioObraAsync(anilistId.ToString(), ct).ConfigureAwait(false);
            var slots = calendario?.AiringSchedule
                .Select(kv => new AiringScheduleSlot(Episode: kv.Key, AiringAtUtc: kv.Value.ToString("O")))
                .ToArray() ?? [];

            info = new SeasonCatalogEntry(
                anilistId: anilistId,
                canonicalTitle: ident?.CanonicalTitle ?? $"AniList {anilistId}",
                aliases: ident?.Aliases ?? [],
                episodes: calendario?.Episodes,
                status: calendario?.Status,
                nextEpisodeNumber: calendario?.NextEpisodeNumber,
                nextAiringAtUtc: calendario?.NextAiringAtUtc?.ToString("O"),
                airingSchedule: slots);
        }

        var obraAntiga = _repo.ObterObra(anilistId);
        var iniAnt = obraAntiga?.Profile.StartFromEpisode ?? 1;
        var canonical = string.IsNullOrWhiteSpace(info.CanonicalTitle) ? $"AniList {anilistId}" : info.CanonicalTitle;

        _repo.SalvarObra(
            anilistId,
            canonical,
            profile,
            titleRomaji: canonical,
            titleEnglish: info.EnglishTitle ?? obraAntiga?.TitleEnglish,
            titleNative: obraAntiga?.TitleNative,
            totalEpisodes: info.Episodes ?? obraAntiga?.TotalEpisodes,
            studio: info.Studio ?? obraAntiga?.Studio,
            coverUrl: info.CoverUrl ?? obraAntiga?.CoverUrl,
            coverLocalPath: info.CoverLocalPath ?? obraAntiga?.CoverLocalPath);

        if (info.Aliases.Count > 0)
        {
            _repo.AdicionarAliases(anilistId, info.Aliases);
        }

        if (info.AiringSchedule.Count > 0
            && !GerenciadorOnDemandService.EhModoOnDemand(profile)
            && profile.ModoDownload != ModoDownload.Faixa)
        {
            SincronizarEpisodiosCalendario(anilistId, info.AiringSchedule, profile);
        }
        else
        {
            GerenciadorOnDemandService.InicializarEpisodiosObra(
                anilistId,
                info.Episodes,
                profile,
                _repo,
                info.AiringSchedule,
                info.Status,
                info.NextEpisodeNumber,
                info.NextAiringAtUtc);
        }

        MarcarAnterioresComoAssistidos(anilistId, profile.StartFromEpisode, iniAnt);
    }

    public bool AtualizarPerfilBusca(int anilistId, SearchProfile profile)
    {
        var obra = _repo.ObterObra(anilistId);
        if (obra is null)
        {
            return false;
        }
        var inicioAnterior = obra.Profile.StartFromEpisode;
        _repo.SalvarObra(
            anilistId,
            obra.CanonicalTitle,
            profile,
            obra.TitleRomaji,
            obra.TitleEnglish,
            obra.TitleNative,
            obra.TotalEpisodes,
            obra.Studio,
            obra.CoverUrl,
            obra.CoverLocalPath);

        MarcarAnterioresComoAssistidos(anilistId, profile.StartFromEpisode, inicioAnterior);
        return true;
    }

    public async Task<bool> RemoverDaWatchlistAsync(
        int anilistId,
        bool removerTorrentsTemp = true,
        CancellationToken ct = default)
    {
        var adquiriu = false;
        if (_cicloLock is not null)
        {
            adquiriu = await _cicloLock.WaitAsync(TimeoutLockManual, ct).ConfigureAwait(false);
        }

        try
        {
            var obra = _repo.ObterObra(anilistId);
            if (removerTorrentsTemp && !string.IsNullOrWhiteSpace(_libraryDir))
            {
                await RemoverMidiaTemporariaObraAsync(anilistId, obra, ct).ConfigureAwait(false);
            }
            return _repo.RemoverObra(anilistId);
        }
        finally
        {
            if (adquiriu) { _cicloLock!.Release(); }
        }
    }

    public IReadOnlyDictionary<string, int> LimparCacheDisco() => _seasonCache.LimparDisco();
}
