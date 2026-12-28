using Ace.Domain;
using Ace.Ports;

namespace Ace.Presentation;

/// <summary>Controlador em memória determinístico e thread-safe para modo --mock, inspeção visual e testes.</summary>
public sealed partial class MockAppController : IAppControllerPort
{
    private readonly Lock _sync = new();
    private readonly List<AnimeSeasonCardDto> _grade = MockSeedData.CriarGradeInicial();
    private readonly List<AnimeSeasonCardDto> _extrasGlobal = MockSeedData.CriarCatalogoBuscaGlobalExtra();
    private readonly List<TrackedAnimeDto> _watchlist = MockSeedData.CriarWatchlistInicial();
    private readonly HashSet<int> _recolhidos = [];
    private readonly List<string> _logs = [];
    private readonly MockStorageAndToolsHelper _helper = new();
    private readonly MockCatalogAndEpisodeHelper _catHelper = new();
    private ConfiguracaoSistema _config;
    private string _nivelLog = "INFO";
    private bool _schedulerAtivo = true;

    public event Action<string>? LogEmitido;
    public event Action<(int Buscados, int Processados)>? CicloConcluido;
    public event Action? EstadoAtualizado;

    public bool InicializacaoInicialConcluida => true;
    public bool SimularYieldAssincrono { get; set; }
    public bool SimularAtualizacaoDisponivel { get; set; }

    public MockAppController(bool devModeInicial = false)
    {
        _config = new() { DevMode = devModeInicial, AutoTranslateSynopses = false, Tema = ThemeTokens.TemaEscuro };
        RegistrarLog("[MOCK] Controlador ACE iniciado em modo de demonstração.");
    }

    public void Iniciar() => RegistrarLog("[MOCK] Agendador de demonstração pronto.");
    public Task<IReadOnlyList<AnimeSeasonCardDto>> CarregarTemporadaCacheAsync(CancellationToken ct = default) => Task.FromResult(CopiarGrade());
    public Task<IReadOnlyList<AnimeSeasonCardDto>> SincronizarTemporadaAsync(CancellationToken ct = default) => SincronizarTemporadaAsync(null, null, false, ct);
    public Task<IReadOnlyList<AnimeSeasonCardDto>> SincronizarTemporadaAsync(string? season, int? year, CancellationToken ct = default) => SincronizarTemporadaAsync(season, year, false, ct);

    public async Task<IReadOnlyList<AnimeSeasonCardDto>> SincronizarTemporadaAsync(string? season, int? year, bool forcarRede, CancellationToken ct = default)
    {
        await YieldSeConfiguradoAsync(ct).ConfigureAwait(false);
        RegistrarLog($"[MOCK] Temporada {ProfileOptions.NormalizarEstacao(season)} {year ?? DateTime.Now.Year} sincronizada.");
        EstadoAtualizado?.Invoke();
        return CopiarGrade();
    }

    public async Task<IReadOnlyList<AnimeSeasonCardDto>> BuscarAnimesGlobalAsync(string query, int page = 1, CancellationToken ct = default)
    {
        await YieldSeConfiguradoAsync(ct).ConfigureAwait(false);
        var termo = (query ?? string.Empty).Trim();
        lock (_sync)
        {
            var idsSeguidos = _watchlist.Select(w => w.AnilistId).ToHashSet();
            return _grade.Concat(_extrasGlobal)
                .Where(a => string.IsNullOrEmpty(termo) || a.Title.Contains(termo, StringComparison.OrdinalIgnoreCase))
                .Select(a => a with { IsTracked = idsSeguidos.Contains(a.AnilistId) }).ToArray();
        }
    }

    public async Task<string?> TraduzirSinopseAsync(int anilistId, string sinopseOriginal, CancellationToken ct = default)
    {
        await YieldSeConfiguradoAsync(ct).ConfigureAwait(false);
        return string.IsNullOrWhiteSpace(sinopseOriginal) ? null : $"[PT-BR] {sinopseOriginal}";
    }

    public async Task<string?> BaixarCapaAsync(int anilistId, string? coverUrl, CancellationToken ct = default)
    {
        await YieldSeConfiguradoAsync(ct).ConfigureAwait(false);
        return null;
    }

    public IReadOnlyList<TrackedAnimeDto> ListarWatchlistSnapshot()
    {
        lock (_sync) { return _watchlist.Select(w => w with { IsCollapsed = _recolhidos.Contains(w.AnilistId) }).ToArray(); }
    }

    public Task AdicionarAWatchlistAsync(int anilistId, CancellationToken ct = default) => AdicionarAWatchlistAsync(anilistId, new SearchProfile(), ct);
    public async Task AdicionarAWatchlistAsync(int anilistId, SearchProfile perfilInicial, CancellationToken ct = default)
    {
        await YieldSeConfiguradoAsync(ct).ConfigureAwait(false);
        List<string> msgs = [];
        lock (_sync) { _catHelper.Adicionar(_grade, _extrasGlobal, _watchlist, anilistId, perfilInicial, m => msgs.Add(m)); }
        EmitirLogs(msgs);
        EstadoAtualizado?.Invoke();
    }

    public async Task RemoverDaWatchlistAsync(int anilistId, CancellationToken ct = default)
    {
        await YieldSeConfiguradoAsync(ct).ConfigureAwait(false);
        List<string> msgs = [];
        lock (_sync) { _catHelper.Remover(_grade, _watchlist, anilistId, m => msgs.Add(m)); }
        EmitirLogs(msgs);
        EstadoAtualizado?.Invoke();
    }

    public bool AtualizarPerfilBusca(int anilistId, SearchProfile novoPerfil)
    {
        bool ok;
        List<string> msgs = [];
        lock (_sync) { ok = _catHelper.AtualizarPerfil(_watchlist, anilistId, novoPerfil, m => msgs.Add(m)); }
        EmitirLogs(msgs);
        if (ok) { EstadoAtualizado?.Invoke(); }
        return ok;
    }

    public IReadOnlySet<int> ObterAnimesRecolhidos() { lock (_sync) { return _recolhidos.ToHashSet(); } }
    public void SalvarAnimesRecolhidos(IEnumerable<int> ids) { lock (_sync) { _recolhidos.Clear(); foreach (var id in ids) { _recolhidos.Add(id); } } }
    public async Task<ResultadoReconciliacaoBatch> ReconciliarBatchObraAsync(int anilistId, string? pastaExtra = null, CancellationToken ct = default)
    {
        await YieldSeConfiguradoAsync(ct).ConfigureAwait(false);
        ResultadoReconciliacaoBatch res;
        List<string> msgs = [];
        lock (_sync) { res = _catHelper.ReconciliarBatchMock(_watchlist, anilistId, m => msgs.Add(m)); }
        EmitirLogs(msgs);
        EstadoAtualizado?.Invoke();
        return res;
    }

    public async Task ExecutarCicloAgoraAsync(CancellationToken ct = default)
    {
        await YieldSeConfiguradoAsync(ct).ConfigureAwait(false);
        RegistrarLog("[MOCK] Ciclo simulado concluído.");
        CicloConcluido?.Invoke((0, 0));
        EstadoAtualizado?.Invoke();
    }

    public Task BuscarEpisodioManualAsync(string episodeId, CancellationToken ct = default) => EditarEpAsync(episodeId, ep => ep with { Status = EpisodeUiStatus.Baixando, ErrorMessage = null, DownloadProgressPercent = 15 }, ct);
    public Task ReproduzirEpisodioAsync(string episodeId, CancellationToken ct = default) => ReproduzirEpisodioAsync(episodeId, false, ct);
    public Task ReproduzirEpisodioAsync(string episodeId, bool fromBeginning, CancellationToken ct = default) => EditarEpAsync(episodeId, ep => ep with { Status = EpisodeUiStatus.EmAndamento, PlaybackPositionMs = fromBeginning ? 0 : ep.PlaybackPositionMs, ProgressRatio = fromBeginning ? 0.0 : Math.Max(0.25, ep.ProgressRatio) }, ct);
    public Task AlternarAssistidoAsync(string episodeId, bool watched, CancellationToken ct = default) => EditarEpAsync(episodeId, ep => ep with { IsWatched = watched, Status = watched ? EpisodeUiStatus.Assistido : EpisodeUiStatus.Pronto, ProgressRatio = watched ? 1.0 : 0.0 }, ct);

    public async Task<(bool Concluido, bool Excluido, string Mensagem)> ConcluirEpisodioAsync(string episodeId, bool excluirVideo, bool sempreExcluir = false, CancellationToken ct = default)
    {
        await YieldSeConfiguradoAsync(ct).ConfigureAwait(false);
        bool alt;
        lock (_sync)
        {
            if (sempreExcluir) { _config = _config with { AutoDeleteWatchedVideo = true }; }
            alt = _catHelper.AtualizarEpisodio(_watchlist, episodeId, ep => ep with { IsWatched = true, Status = EpisodeUiStatus.Assistido, ProgressRatio = 1.0, ProcessedFilePath = excluirVideo ? null : ep.ProcessedFilePath });
        }
        if (alt) { EstadoAtualizado?.Invoke(); }
        return (true, excluirVideo, excluirVideo ? "Episódio concluído e arquivo removido (mock)." : "Episódio marcado como assistido (mock).");
    }

    public bool AbrirPastaEpisodio(string episodeId) => true;
    public async Task ResetarErroEpisodioAsync(string episodeId, CancellationToken ct = default)
    {
        await EditarEpAsync(episodeId, ep => ep with { Status = EpisodeUiStatus.Buscando, ErrorMessage = null, RetryCount = 0 }, ct).ConfigureAwait(false);
        RegistrarLog($"[DEV] Erro resetado para {episodeId}.");
    }

    public async Task<IReadOnlyList<ReleaseCandidateItemDto>> ListarCandidatosEpisodioAsync(string episodeId, CancellationToken ct = default)
    {
        await YieldSeConfiguradoAsync(ct).ConfigureAwait(false);
        lock (_sync) { return _helper.ListarCandidatosMock(episodeId); }
    }

    public async Task EnfileirarReleaseManualAsync(string episodeId, ReleaseCandidate candidato, CancellationToken ct = default)
    {
        await EditarEpAsync(episodeId, ep => ep with { Status = EpisodeUiStatus.Baixando, ErrorMessage = null, TorrentHash = candidato.TorrentHash, DownloadProgressPercent = 5 }, ct).ConfigureAwait(false);
        RegistrarLog($"[MOCK] Release manual enfileirado: {candidato.RawTitle}");
    }

    public async Task ForcarTraducaoEpisodioAsync(string episodeId, CancellationToken ct = default)
    {
        await YieldSeConfiguradoAsync(ct).ConfigureAwait(false);
        List<string> msgs = [];
        lock (_sync) { _catHelper.ForcarTraducaoMock(_watchlist, episodeId, m => msgs.Add(m)); }
        EmitirLogs(msgs);
        EstadoAtualizado?.Invoke();
    }

    public Task<(ReleaseCandidate? Candidato, string? Erro)> BuscarCandidatoSubstituicaoPtAsync(string episodeId, CancellationToken ct = default)
        => Task.FromResult<(ReleaseCandidate?, string?)>((new ReleaseCandidate("[Mock-PT] Ep 01 [PT-BR].mkv", "Ep", 1, false, "MockPT", "1080p", "x264", "magnet:?xt=urn:btih:ptmock1234567890", "ptmock1234567890", "", SizeBytes: 420_000_000, HasPtSub: true), null));
    public Task<(bool Iniciado, string Mensagem)> ConfirmarSubstituicaoPtAsync(string episodeId, ReleaseCandidate candidato, CancellationToken ct = default) => ExecutarSubstituicaoPtAsync(episodeId, ct);
    public Task<(bool Iniciado, string Mensagem)> BuscarEIniciarSubstituicaoPtAsync(string episodeId, CancellationToken ct = default) => ExecutarSubstituicaoPtAsync(episodeId, ct);
    public async Task CancelarSubstituicaoPtAsync(string episodeId, CancellationToken ct = default)
    {
        await YieldSeConfiguradoAsync(ct).ConfigureAwait(false);
        List<string> msgs = [];
        lock (_sync) { _catHelper.CancelarSubstituicaoPtMock(_watchlist, episodeId, m => msgs.Add(m)); }
        EmitirLogs(msgs);
        EstadoAtualizado?.Invoke();
    }

    private Task YieldSeConfiguradoAsync(CancellationToken ct) => SimularYieldAssincrono ? Task.Run(static () => { }, ct) : Task.CompletedTask;
    private IReadOnlyList<AnimeSeasonCardDto> CopiarGrade() { lock (_sync) { return _grade.ToArray(); } }
    private void EmitirLogs(List<string> msgs) { foreach (var m in msgs) { RegistrarLog(m); } }
    private void RegistrarLog(string msg) { lock (_sync) { _logs.Add(msg); if (_logs.Count > 400) { _logs.RemoveAt(0); } } LogEmitido?.Invoke(msg); }
}
