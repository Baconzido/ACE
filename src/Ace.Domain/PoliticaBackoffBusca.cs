namespace Ace.Domain;

/// <summary>Política pura e determinística de backoff progressivo para buscas no indexador e traduções.</summary>
public static class PoliticaBackoffBusca
{
    public static readonly TimeSpan JanelaSobrevivenciaBusca = TimeSpan.FromHours(48);
    public const int MinimoTentativasAntesDeEsgotarBusca = 12;
    public const int MaximoTentativasSemAiring = 55;
    public const int MaximoTentativasTraducao = 3;

    /// <summary>Retorna o intervalo mínimo entre tentativas automáticas de busca no indexador.</summary>
    public static TimeSpan ObterIntervaloMinimoBusca(int retryCount) => retryCount switch
    {
        <= 0 => TimeSpan.Zero,
        <= 3 => TimeSpan.FromMinutes(5),
        <= 7 => TimeSpan.FromMinutes(15),
        _ => TimeSpan.FromMinutes(60),
    };

    /// <summary>Retorna o intervalo mínimo entre retentativas automáticas de tradução local.</summary>
    public static TimeSpan ObterIntervaloMinimoTraducao(int retryCount) => retryCount switch
    {
        <= 0 => TimeSpan.Zero,
        1 => TimeSpan.FromMinutes(5),
        _ => TimeSpan.FromMinutes(15),
    };

    /// <summary>Indica se o episódio pode ser consultado automaticamente no indexador neste instante.</summary>
    public static bool PodeTentarBuscaAutomatica(
        TrackedEpisode ep,
        DateTimeOffset agoraUtc,
        bool ignorarEsperaBackoff = false)
    {
        if (ignorarEsperaBackoff)
        {
            return true;
        }

        var refUtc = agoraUtc.ToUniversalTime();
        if (!Formatadores.EpisodioLiberadoParaBusca(ep.AiringAtUtc, refUtc))
        {
            return false;
        }

        if (ep.RetryCount <= 0 || string.IsNullOrWhiteSpace(ep.LastAttemptAtUtc))
        {
            return true;
        }

        var ultimaTentativa = Formatadores.ParseIsoUtc(ep.LastAttemptAtUtc);
        if (ultimaTentativa is null)
        {
            return true;
        }

        return (refUtc - ultimaTentativa.Value) >= ObterIntervaloMinimoBusca(ep.RetryCount);
    }

    /// <summary>Determina se o episódio esgotou a janela de 48h e deve transicionar para erro de busca.</summary>
    public static bool DeveMarcarErroAposFalhaBusca(
        TrackedEpisode ep,
        int novoRetryCount,
        DateTimeOffset agoraUtc)
    {
        if (novoRetryCount < MinimoTentativasAntesDeEsgotarBusca)
        {
            return false;
        }

        var dtAiring = Formatadores.ParseIsoUtc(ep.AiringAtUtc);
        if (dtAiring is null)
        {
            return novoRetryCount >= MaximoTentativasSemAiring;
        }

        var liberacaoUtc = dtAiring.Value.AddMinutes(Formatadores.CarenciaPosExibicaoMinutos);
        return (agoraUtc.ToUniversalTime() - liberacaoUtc) >= JanelaSobrevivenciaBusca;
    }

    /// <summary>Indica se o episódio em tradução já cumpriu a espera mínima para nova tentativa.</summary>
    public static bool PodeTentarTraducaoAutomatica(TrackedEpisode ep, DateTimeOffset agoraUtc)
    {
        if (ep.RetryCount <= 0 || string.IsNullOrWhiteSpace(ep.LastAttemptAtUtc))
        {
            return true;
        }

        var ultimaTentativa = Formatadores.ParseIsoUtc(ep.LastAttemptAtUtc);
        if (ultimaTentativa is null)
        {
            return true;
        }

        return (agoraUtc.ToUniversalTime() - ultimaTentativa.Value) >= ObterIntervaloMinimoTraducao(ep.RetryCount);
    }

    /// <summary>Indica se o episódio esgotou as tentativas permitidas de tradução local.</summary>
    public static bool DeveMarcarErroAposFalhaTraducao(
        int novoRetryCount,
        int maxTentativasTraducao = MaximoTentativasTraducao) =>
        novoRetryCount >= Math.Max(1, maxTentativasTraducao);
}
