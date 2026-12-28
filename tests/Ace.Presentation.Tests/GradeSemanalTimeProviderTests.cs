using Ace.Presentation;
using Ace.Presentation.ViewModels;
using Xunit;

namespace Ace.Presentation.Tests;

public sealed class GradeSemanalTimeProviderTests
{
    private sealed class FakeTimeProvider(DateTimeOffset utcNow, TimeZoneInfo localTimeZone) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
        public override TimeZoneInfo LocalTimeZone => localTimeZone;
    }

    [Fact]
    public void GradeSemanalViewModel_UsaTimeProviderNaViradaDeDiaUtcVsMenos03()
    {
        // Domingo 2026-12-27 23:30 UTC -> Domingo 20:30 no fuso -03:00 (weekday 6) vs Segunda 00:30 em UTC+1 (weekday 0).
        var instanteUtc = new DateTimeOffset(2026, 12, 27, 23, 30, 0, TimeSpan.Zero);
        var fusoMenos3 = TimeZoneInfo.CreateCustomTimeZone("BRT-Test", TimeSpan.FromHours(-3), "BRT-Test", "BRT-Test");
        var fusoMais1 = TimeZoneInfo.CreateCustomTimeZone("CET-Test", TimeSpan.FromHours(1), "CET-Test", "CET-Test");

        var cards = new[]
        {
            new AnimeSeasonCardDto(1, "Obra Domingo", null, 12, "Sinopse", null, null, 1, "20:00", WeekdayIndex: 6, IsTracked: false),
            new AnimeSeasonCardDto(2, "Obra Segunda", null, 12, "Sinopse", null, null, 1, "00:30", WeekdayIndex: 0, IsTracked: false),
        };

        var vmBrt = new GradeSemanalViewModel(new FakeTimeProvider(instanteUtc, fusoMenos3));
        vmBrt.DefinirDadosBrutos(cards, selecionarDiaInicial: true);
        Assert.Equal(6, vmBrt.DiaSelecionado);

        var vmCet = new GradeSemanalViewModel(new FakeTimeProvider(instanteUtc, fusoMais1));
        vmCet.DefinirDadosBrutos(cards, selecionarDiaInicial: true);
        Assert.Equal(0, vmCet.DiaSelecionado);
    }

    [Fact]
    public void ConfiguracoesEArmazenamentoViewModels_AceitamSubinterfacesIspSemIAppControllerPort()
    {
        var ctrl = new MockAppController();
        IConfiguracaoControllerPort cfgPort = ctrl;
        IArmazenamentoControllerPort armPort = ctrl;
        IAtualizacaoFerramentasControllerPort ferrPort = ctrl;

        var cfgVm = new ConfiguracoesViewModel(cfgPort, armPort, ferrPort);
        var armVm = new ArmazenamentoViewModel(armPort);

        Assert.Equal(ctrl.ObterConfiguracaoAtual().LibraryDir, cfgVm.Draft.LibraryDir);
        Assert.NotNull(cfgVm.Armazenamento);
        Assert.NotNull(armVm.EspacoBibliotecaTexto);
    }
}
