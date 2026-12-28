using Ace.Domain;

namespace Ace.Domain.Tests;

public sealed class PoliticaBackoffBuscaTests
{
    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 5)]
    [InlineData(3, 5)]
    [InlineData(4, 15)]
    [InlineData(7, 15)]
    [InlineData(8, 60)]
    [InlineData(20, 60)]
    public void ObterIntervaloMinimoBusca_SegueEscadaProgressiva5m15m60m(int retries, int minutosEsperados)
    {
        Assert.Equal(TimeSpan.FromMinutes(minutosEsperados), PoliticaBackoffBusca.ObterIntervaloMinimoBusca(retries));
    }

    [Fact]
    public void PodeTentarBuscaAutomatica_RespeitaIntervaloEIgnorarEsperaManual()
    {
        var t0 = new DateTimeOffset(2026, 5, 1, 12, 30, 0, TimeSpan.Zero);
        var airing = t0.AddMinutes(-30).ToString("O");

        var epInicial = new TrackedEpisode("1:ep01", 1, 1.0, airing, EpisodeStatus.NaJanelaDeBusca);
        Assert.True(PoliticaBackoffBusca.PodeTentarBuscaAutomatica(epInicial, t0));

        var epRetry1 = epInicial with { RetryCount = 1, LastAttemptAtUtc = Formatadores.FormatarIsoUtc(t0) };
        Assert.False(PoliticaBackoffBusca.PodeTentarBuscaAutomatica(epRetry1, t0.AddMinutes(4)));
        Assert.True(PoliticaBackoffBusca.PodeTentarBuscaAutomatica(epRetry1, t0.AddMinutes(5)));
        Assert.True(PoliticaBackoffBusca.PodeTentarBuscaAutomatica(epRetry1, t0.AddMinutes(1), ignorarEsperaBackoff: true));

        var epRetry4 = epInicial with { RetryCount = 4, LastAttemptAtUtc = Formatadores.FormatarIsoUtc(t0) };
        Assert.False(PoliticaBackoffBusca.PodeTentarBuscaAutomatica(epRetry4, t0.AddMinutes(14)));
        Assert.True(PoliticaBackoffBusca.PodeTentarBuscaAutomatica(epRetry4, t0.AddMinutes(15)));

        var epRetry8 = epInicial with { RetryCount = 8, LastAttemptAtUtc = Formatadores.FormatarIsoUtc(t0) };
        Assert.False(PoliticaBackoffBusca.PodeTentarBuscaAutomatica(epRetry8, t0.AddMinutes(59)));
        Assert.True(PoliticaBackoffBusca.PodeTentarBuscaAutomatica(epRetry8, t0.AddMinutes(60)));
    }

    [Fact]
    public void DeveMarcarErroAposFalhaBusca_ProtegeEpisodioAntigoEExige48hMaisTentativasMinimas()
    {
        var t0 = new DateTimeOffset(2026, 5, 1, 12, 30, 0, TimeSpan.Zero);
        var epSimulcast = new TrackedEpisode("1:ep01", 1, 1.0, t0.AddMinutes(-30).ToString("O"));

        // Antes de 48h, mesmo com 20 tentativas, não esgota
        Assert.False(PoliticaBackoffBusca.DeveMarcarErroAposFalhaBusca(epSimulcast, 20, t0.AddHours(47).AddMinutes(59)));
        // Após 48h com poucas tentativas (ex.: PC ficou desligado), ainda não esgota
        Assert.False(PoliticaBackoffBusca.DeveMarcarErroAposFalhaBusca(epSimulcast, 5, t0.AddHours(48)));
        // Após 48h com >= 12 tentativas, esgota
        Assert.True(PoliticaBackoffBusca.DeveMarcarErroAposFalhaBusca(epSimulcast, 12, t0.AddHours(48)));

        // Episódio antigo recém-adicionado (exibido há 2 anos) não morre na primeira falha
        var epAntigo = new TrackedEpisode("2:ep01", 2, 1.0, t0.AddYears(-2).ToString("O"));
        Assert.False(PoliticaBackoffBusca.DeveMarcarErroAposFalhaBusca(epAntigo, 1, t0));
        Assert.False(PoliticaBackoffBusca.DeveMarcarErroAposFalhaBusca(epAntigo, 11, t0.AddHours(4)));
        Assert.True(PoliticaBackoffBusca.DeveMarcarErroAposFalhaBusca(epAntigo, 12, t0.AddHours(5)));
    }

    [Fact]
    public void TraducaoAutomatica_AplicaBackoff5m15mELimiteDeTresTentativas()
    {
        var t0 = new DateTimeOffset(2026, 5, 1, 15, 0, 0, TimeSpan.Zero);
        var ep = new TrackedEpisode("3:ep01", 3, 1.0, t0.AddHours(-2).ToString("O"), EpisodeStatus.TraduzindoLegenda);

        Assert.True(PoliticaBackoffBusca.PodeTentarTraducaoAutomatica(ep, t0));

        var ep1 = ep with { RetryCount = 1, LastAttemptAtUtc = Formatadores.FormatarIsoUtc(t0) };
        Assert.False(PoliticaBackoffBusca.PodeTentarTraducaoAutomatica(ep1, t0.AddMinutes(4)));
        Assert.True(PoliticaBackoffBusca.PodeTentarTraducaoAutomatica(ep1, t0.AddMinutes(5)));

        var ep2 = ep with { RetryCount = 2, LastAttemptAtUtc = Formatadores.FormatarIsoUtc(t0) };
        Assert.False(PoliticaBackoffBusca.PodeTentarTraducaoAutomatica(ep2, t0.AddMinutes(14)));
        Assert.True(PoliticaBackoffBusca.PodeTentarTraducaoAutomatica(ep2, t0.AddMinutes(15)));

        Assert.False(PoliticaBackoffBusca.DeveMarcarErroAposFalhaTraducao(2));
        Assert.True(PoliticaBackoffBusca.DeveMarcarErroAposFalhaTraducao(3));
    }
}
