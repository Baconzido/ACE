using Ace.Domain;
using Ace.Ports;

namespace Ace.Services;

/// <summary>Executa ciclos atômicos do pipeline de episódios, downloads e monitoramento do player.</summary>
public sealed class CoordenadorCicloPipelineService : IDisposable
{
    private static readonly TimeSpan TimeoutLockManual = TimeSpan.FromSeconds(15);

    private readonly IRepositoryPort _repo;
    private readonly PipelineEpisodiosService _pipeline;
    private readonly GerenciadorPlayerService _playerMgr;
    private readonly SubstituicaoPtService? _substituicaoPt;
    private readonly SemaphoreSlim _cicloLock;
    private readonly bool _ownsLock;
    private readonly Action<AppEvent> _emitirEvento;

    public CoordenadorCicloPipelineService(
        IRepositoryPort repo,
        PipelineEpisodiosService pipeline,
        GerenciadorPlayerService playerMgr,
        Action<AppEvent> emitirEvento,
        SemaphoreSlim? cicloLock = null,
        SubstituicaoPtService? substituicaoPt = null)
    {
        _repo = repo;
        _pipeline = pipeline;
        _playerMgr = playerMgr;
        _emitirEvento = emitirEvento;
        _ownsLock = cicloLock is null;
        _cicloLock = cicloLock ?? new SemaphoreSlim(1, 1);
        _substituicaoPt = substituicaoPt;
    }

    public bool EpisodioEstaEmBatch(TrackedEpisode ep)
    {
        var th = (ep.TorrentHash ?? string.Empty).Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(th))
        {
            return false;
        }
        return _repo.ListarEpisodios(ep.AnilistId)
            .Count(item => string.Equals((item.TorrentHash ?? string.Empty).Trim(), th, StringComparison.OrdinalIgnoreCase)) >= 2;
    }

    public Task<double> ObterProgressoDownloadAsync(TrackedEpisode ep, CancellationToken ct = default) =>
        _pipeline.ObterProgressoDownloadAsync(ep, ct);

    public Task<Dictionary<string, double>> ObterProgressosDownloadAsync(
        IReadOnlyList<TrackedEpisode> episodios,
        CancellationToken ct = default) =>
        _pipeline.ObterProgressosDownloadAsync(episodios, ct);

    public Task<Dictionary<string, int>> ExecutarCicloSchedulerAsync(
        DateTimeOffset? agoraUtc = null,
        CancellationToken ct = default) =>
        ExecutarCicloCoreAsync(agoraUtc, TimeSpan.Zero, ct);

    public Task<Dictionary<string, int>> ExecutarCicloManualAsync(
        DateTimeOffset? agoraUtc = null,
        CancellationToken ct = default) =>
        ExecutarCicloCoreAsync(agoraUtc, TimeoutLockManual, ct);

    private async Task<Dictionary<string, int>> ExecutarCicloCoreAsync(
        DateTimeOffset? agoraUtc,
        TimeSpan esperaLock,
        CancellationToken ct)
    {
        if (!await _cicloLock.WaitAsync(esperaLock, ct).ConfigureAwait(false))
        {
            return new Dictionary<string, int>(StringComparer.Ordinal)
            {
                ["promovidos"] = 0,
                ["buscados"] = 0,
                ["processados"] = 0,
                ["substituidos"] = 0,
            };
        }

        try
        {
            var promovidos = _pipeline.PromoverEpisodiosExibidos(agoraUtc);
            var buscados = await _pipeline.ProcessarJanelaDeBuscaAsync(agoraUtc, ct).ConfigureAwait(false);
            var processados = await _pipeline.ProcessarDownloadsELegendasAsync(agoraUtc, ct).ConfigureAwait(false);
            var substituidos = _substituicaoPt is not null
                ? await _substituicaoPt.ProcessarSubstituicoesAtivasAsync(ct).ConfigureAwait(false)
                : [];
            var epPlayer = _playerMgr.MonitorDedicadoAtivo
                ? null
                : await _playerMgr.MonitorarSessaoPlayerAtivaAsync(ct).ConfigureAwait(false);

            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var ep in promovidos.Concat(buscados).Concat(processados).Concat(substituidos))
            {
                ids.Add(ep.EpisodeId);
            }

            var emDl = _repo.ListarEpisodios(status: EpisodeStatus.Baixando)
                .Where(e => !ids.Contains(e.EpisodeId));

            foreach (var ep in promovidos.Concat(buscados).Concat(processados).Concat(substituidos).Concat(emDl))
            {
                var vigente = _repo.ObterEpisodio(ep.EpisodeId);
                if (vigente is not null)
                {
                    _emitirEvento(new EpisodioAtualizado(vigente));
                }
            }
            if (epPlayer is not null)
            {
                _emitirEvento(new EpisodioAtualizado(epPlayer));
            }

            var qtdBuscados = buscados.Count(ep => ep.Status != EpisodeStatus.AguardandoExibicao);
            var resumo = new Dictionary<string, int>(StringComparer.Ordinal)
            {
                ["promovidos"] = promovidos.Count,
                ["buscados"] = qtdBuscados,
                ["processados"] = processados.Count + substituidos.Count,
                ["substituidos"] = substituidos.Count,
            };
            _emitirEvento(new CicloConcluido(resumo));
            return resumo;
        }
        finally
        {
            _cicloLock.Release();
        }
    }

    public async Task<TrackedEpisode?> BuscarEpisodioManualAsync(
        string episodeId,
        bool forcarFuturo = false,
        CancellationToken ct = default)
    {
        if (!await _cicloLock.WaitAsync(TimeoutLockManual, ct).ConfigureAwait(false))
        {
            _emitirEvento(new LogEmitido("INFO", "Aguarde a conclusão do processamento em andamento antes de forçar nova busca."));
            return _repo.ObterEpisodio(episodeId);
        }

        try
        {
            var ep = _repo.ObterEpisodio(episodeId);
            if (ep is null)
            {
                return null;
            }
            var atualizado = await _pipeline.BuscarEEnfileirarEpisodioAsync(
                ep, forcarFuturo: forcarFuturo, ct: ct, ignorarEsperaBackoff: true).ConfigureAwait(false);
            return NotificarEp(_repo.ObterEpisodio(episodeId) ?? atualizado);
        }
        finally
        {
            _cicloLock.Release();
        }
    }

    public TrackedEpisode? ResetarErroEpisodio(string episodeId)
    {
        var ep = _repo.ObterEpisodio(episodeId);
        return ep is null ? null : NotificarEp(_pipeline.ResetarErroEpisodio(ep));
    }

    public async Task<TrackedEpisode?> ForcarTraducaoEpisodioAsync(
        string episodeId,
        CancellationToken ct = default)
    {
        await _cicloLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var ep = _repo.ObterEpisodio(episodeId);
            if (ep is null)
            {
                return null;
            }
            _playerMgr.EncerrarPlayerAtivoSeEpisodio(ep.EpisodeId);
            _emitirEvento(new EpisodioAtualizado(ep with
            {
                Status = EpisodeStatus.TraduzindoLegenda,
                ErrorMessage = null,
            }));
            var res = await _pipeline.ForcarTraducaoEpisodioAsync(ep, ct).ConfigureAwait(false);
            return NotificarEp(_repo.ObterEpisodio(episodeId) ?? res);
        }
        finally
        {
            _cicloLock.Release();
        }
    }

    public void Dispose()
    {
        if (_ownsLock)
        {
            _cicloLock.Dispose();
        }
    }

    private TrackedEpisode? NotificarEp(TrackedEpisode? ep)
    {
        if (ep is not null)
        {
            _emitirEvento(new EpisodioAtualizado(ep));
        }
        return ep;
    }
}
