using Ace.Presentation;
using Xunit;

namespace Ace.Presentation.Tests;

public sealed class MainWindowViewModelTests
{
    private sealed class FakeGuiPort : IInterfaceGraficaPort
    {
        public int DispatchChamadas { get; private set; }
        public void Dispatch(Action callback)
        {
            DispatchChamadas++;
            callback();
        }
        public void Schedule(int delayMs, Action callback) { }
        public void Run() { }
        public void Close() { }
    }

    [Fact]
    public async Task InicializarAsync_CarregaMockComTodosOsOitoEstadosEContadores()
    {
        var controller = new MockAppController();
        var vm = new MainWindowViewModel(controller, new FakeGuiPort(), modoMock: true);

        await vm.InicializarAsync();
        vm.DiaSelecionado = SeasonGridState.DiaTodosIndex;

        Assert.Equal(6, vm.GradeFiltrada.Count);
        Assert.Equal(3, vm.WatchlistFiltrada.Count);
        Assert.Equal(6, vm.Contadores.TotalGrade);
        Assert.Equal(3, vm.Contadores.TotalWatchlist);
        Assert.Equal(2, vm.Contadores.EmAndamento);
        Assert.Equal(3, vm.Contadores.Downloads);

        var estados = vm.WatchlistFiltrada.SelectMany(w => w.Episodes).Select(e => e.Status).ToHashSet();
        Assert.Equal(8, estados.Count);
    }

    [Fact]
    public async Task AcoesWatchlistETema_AtualizamEstadoEProjecoes()
    {
        var controller = new MockAppController();
        var vm = new MainWindowViewModel(controller, new FakeGuiPort(), modoMock: true);

        await vm.InicializarAsync();
        vm.DiaSelecionado = SeasonGridState.DiaTodosIndex;

        // Dandadan (172463) começa fora da watchlist no MockAppController
        await vm.AdicionarAnimeAsync(172463);
        Assert.Equal(4, vm.Contadores.TotalWatchlist);
        Assert.True(vm.GradeFiltrada.First(a => a.AnilistId == 172463).IsTracked);

        await vm.RemoverAnimeAsync(172463);
        Assert.Equal(3, vm.Contadores.TotalWatchlist);
        Assert.False(vm.GradeFiltrada.First(a => a.AnilistId == 172463).IsTracked);

        vm.AlterarTema("dos");
        Assert.Equal(ThemeTokens.TemaMsDos, vm.TemaAtual);
        Assert.Equal("Consolas", vm.PaletaAtual.FontePadrao);

        vm.AlternarScheduler();
        Assert.False(vm.StatusSistema.SchedulerAtivo);
    }

    [Fact]
    public async Task InicializarEExecutarCiclo_DespachamMutacoesDeEstadoViaInterfaceGraficaPort()
    {
        var controller = new MockAppController();
        var gui = new FakeGuiPort();
        var vm = new MainWindowViewModel(controller, gui, modoMock: true);

        await vm.InicializarAsync();
        var aposInit = gui.DispatchChamadas;
        Assert.True(aposInit >= 3);

        await vm.ExecutarCicloAsync();
        Assert.True(gui.DispatchChamadas >= aposInit + 3);
    }

    [Fact]
    public async Task MainWindowViewModel_Dispose_DesassinaEventosDoControlador()
    {
        var controller = new MockAppController();
        var vm = new MainWindowViewModel(controller, new FakeGuiPort(), modoMock: true);
        var disparou = false;

        vm.Dispose();
        vm.PropertyChanged += (_, _) => disparou = true;

        await controller.ExecutarCicloAgoraAsync();
        controller.SalvarTema("claro");

        Assert.False(disparou);
    }

    [Fact]
    public async Task MainWindowViewModel_MapeamentoUmParaUm_EvitaEventStormNaGradeERodape()
    {
        var controller = new MockAppController();
        var vm = new MainWindowViewModel(controller, new FakeGuiPort(), modoMock: true);
        await vm.InicializarAsync();
        vm.DiaSelecionado = SeasonGridState.DiaTodosIndex;

        var eventos = new List<string?>();
        vm.PropertyChanged += (_, e) => eventos.Add(e.PropertyName);

        vm.Grade.AtualizarCapaLocal(21519, @"C:\capas\21519.jpg");
        Assert.InRange(eventos.Count, 1, 2);

        eventos.Clear();
        vm.Rodape.RegistrarLinha("Mensagem amigável");
        Assert.InRange(eventos.Count, 1, 2);
    }

    [Fact]
    public async Task MainWindowViewModel_OperacoesOcupadasSobrepostas_MantemOcupadoAteAmbasConcluirem()
    {
        var baseCtrl = new MockAppController();
        var tcs1 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var tcs2 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var wrapper = new ControladorSobrepostoFake(baseCtrl, tcs1.Task, tcs2.Task);
        var vm = new MainWindowViewModel(wrapper, new FakeGuiPort(), modoMock: true);

        var t1 = vm.ExecutarCicloAsync();
        var t2 = vm.OtimizarHardlinksAsync();
        Assert.True(vm.Ocupado);

        tcs1.SetResult();
        await t1;
        Assert.True(vm.Ocupado);

        tcs2.SetResult();
        await t2;
        Assert.False(vm.Ocupado);

        wrapper.FalharCiclo = true;
        await vm.ExecutarCicloAsync();
        Assert.False(vm.Ocupado);
        Assert.Contains("falha simulada", vm.MensagemStatus, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task MainWindowViewModel_TraducaoSinopses_NaoLancaUnobservedENaoCorrompeSnapshot()
    {
        var baseCtrl = new MockAppController();
        var wrapper = new ControladorSinopseFalhaFake(baseCtrl);
        var vm = new MainWindowViewModel(wrapper, new FakeGuiPort(), modoMock: true);
        await vm.InicializarAsync();
        vm.DiaSelecionado = SeasonGridState.DiaTodosIndex;

        await vm.TraduzirSinopsesVisiveisEmSegundoPlanoAsync();

        Assert.Contains(vm.GradeFiltrada, c => !string.IsNullOrWhiteSpace(c.TranslatedSynopsis));
    }

    private sealed class ControladorSobrepostoFake(IAppControllerPort inner, Task cicloTask, Task hardlinksTask) : IAppControllerPort
    {
        public bool FalharCiclo { get; set; }
        public event Action<string>? LogEmitido { add => inner.LogEmitido += value; remove => inner.LogEmitido -= value; }
        public event Action<(int Buscados, int Processados)>? CicloConcluido { add => inner.CicloConcluido += value; remove => inner.CicloConcluido -= value; }
        public event Action? EstadoAtualizado { add => inner.EstadoAtualizado += value; remove => inner.EstadoAtualizado -= value; }
        public bool InicializacaoInicialConcluida => inner.InicializacaoInicialConcluida;
        public void Iniciar() => inner.Iniciar();
        public Task<IReadOnlyList<AnimeSeasonCardDto>> CarregarTemporadaCacheAsync(CancellationToken ct = default) => inner.CarregarTemporadaCacheAsync(ct);
        public Task<IReadOnlyList<AnimeSeasonCardDto>> SincronizarTemporadaAsync(CancellationToken ct = default) => inner.SincronizarTemporadaAsync(ct);
        public Task<IReadOnlyList<AnimeSeasonCardDto>> SincronizarTemporadaAsync(string? season, int? year, CancellationToken ct = default) => inner.SincronizarTemporadaAsync(season, year, ct);
        public Task<IReadOnlyList<AnimeSeasonCardDto>> SincronizarTemporadaAsync(string? season, int? year, bool forcarRede, CancellationToken ct = default) => inner.SincronizarTemporadaAsync(season, year, forcarRede, ct);
        public Task<IReadOnlyList<AnimeSeasonCardDto>> BuscarAnimesGlobalAsync(string query, int page = 1, CancellationToken ct = default) => inner.BuscarAnimesGlobalAsync(query, page, ct);
        public Task<string?> TraduzirSinopseAsync(int anilistId, string sinopseOriginal, CancellationToken ct = default) => inner.TraduzirSinopseAsync(anilistId, sinopseOriginal, ct);
        public Task<string?> BaixarCapaAsync(int anilistId, string? coverUrl, CancellationToken ct = default) => inner.BaixarCapaAsync(anilistId, coverUrl, ct);
        public IReadOnlyList<TrackedAnimeDto> ListarWatchlistSnapshot() => inner.ListarWatchlistSnapshot();
        public Task AdicionarAWatchlistAsync(int anilistId, CancellationToken ct = default) => inner.AdicionarAWatchlistAsync(anilistId, ct);
        public Task AdicionarAWatchlistAsync(int anilistId, Ace.Domain.SearchProfile perfilInicial, CancellationToken ct = default) => inner.AdicionarAWatchlistAsync(anilistId, perfilInicial, ct);
        public Task RemoverDaWatchlistAsync(int anilistId, CancellationToken ct = default) => inner.RemoverDaWatchlistAsync(anilistId, ct);
        public bool AtualizarPerfilBusca(int anilistId, Ace.Domain.SearchProfile novoPerfil) => inner.AtualizarPerfilBusca(anilistId, novoPerfil);
        public IReadOnlySet<int> ObterAnimesRecolhidos() => inner.ObterAnimesRecolhidos();
        public void SalvarAnimesRecolhidos(IEnumerable<int> ids) => inner.SalvarAnimesRecolhidos(ids);
        public Task<Ace.Domain.ResultadoReconciliacaoBatch> ReconciliarBatchObraAsync(int anilistId, string? pastaExtra = null, CancellationToken ct = default) => inner.ReconciliarBatchObraAsync(anilistId, pastaExtra, ct);
        public async Task ExecutarCicloAgoraAsync(CancellationToken ct = default) { if (FalharCiclo) { throw new InvalidOperationException("falha simulada"); } await cicloTask; }
        public Task BuscarEpisodioManualAsync(string episodeId, CancellationToken ct = default) => inner.BuscarEpisodioManualAsync(episodeId, ct);
        public Task ReproduzirEpisodioAsync(string episodeId, CancellationToken ct = default) => inner.ReproduzirEpisodioAsync(episodeId, ct);
        public Task ReproduzirEpisodioAsync(string episodeId, bool fromBeginning, CancellationToken ct = default) => inner.ReproduzirEpisodioAsync(episodeId, fromBeginning, ct);
        public Task AlternarAssistidoAsync(string episodeId, bool watched, CancellationToken ct = default) => inner.AlternarAssistidoAsync(episodeId, watched, ct);
        public Task<(bool Concluido, bool Excluido, string Mensagem)> ConcluirEpisodioAsync(string episodeId, bool excluirVideo, bool sempreExcluir = false, CancellationToken ct = default) => inner.ConcluirEpisodioAsync(episodeId, excluirVideo, sempreExcluir, ct);
        public bool AbrirPastaEpisodio(string episodeId) => inner.AbrirPastaEpisodio(episodeId);
        public Task ResetarErroEpisodioAsync(string episodeId, CancellationToken ct = default) => inner.ResetarErroEpisodioAsync(episodeId, ct);
        public Task<IReadOnlyList<ReleaseCandidateItemDto>> ListarCandidatosEpisodioAsync(string episodeId, CancellationToken ct = default) => inner.ListarCandidatosEpisodioAsync(episodeId, ct);
        public Task EnfileirarReleaseManualAsync(string episodeId, Ace.Domain.ReleaseCandidate candidato, CancellationToken ct = default) => inner.EnfileirarReleaseManualAsync(episodeId, candidato, ct);
        public Task ForcarTraducaoEpisodioAsync(string episodeId, CancellationToken ct = default) => inner.ForcarTraducaoEpisodioAsync(episodeId, ct);
        public Task<(Ace.Domain.ReleaseCandidate? Candidato, string? Erro)> BuscarCandidatoSubstituicaoPtAsync(string episodeId, CancellationToken ct = default) => inner.BuscarCandidatoSubstituicaoPtAsync(episodeId, ct);
        public Task<(bool Iniciado, string Mensagem)> ConfirmarSubstituicaoPtAsync(string episodeId, Ace.Domain.ReleaseCandidate candidato, CancellationToken ct = default) => inner.ConfirmarSubstituicaoPtAsync(episodeId, candidato, ct);
        public Task<(bool Iniciado, string Mensagem)> BuscarEIniciarSubstituicaoPtAsync(string episodeId, CancellationToken ct = default) => inner.BuscarEIniciarSubstituicaoPtAsync(episodeId, ct);
        public Task CancelarSubstituicaoPtAsync(string episodeId, CancellationToken ct = default) => inner.CancelarSubstituicaoPtAsync(episodeId, ct);
        public async Task<Ace.Domain.ResultadoOtimizacaoBiblioteca> OtimizarHardlinksAsync(CancellationToken ct = default) { await hardlinksTask; return await inner.OtimizarHardlinksAsync(ct); }
        public Task<Ace.Domain.DiagnosticoArmazenamentoDisco> InspecionarArmazenamentoAsync(CancellationToken ct = default) => inner.InspecionarArmazenamentoAsync(ct);
        public Task<Ace.Domain.ResultadoLimpezaSobrasDisco> LimparSobrasDiscoAsync(bool removerTorrentsOrfaos = true, CancellationToken ct = default) => inner.LimparSobrasDiscoAsync(removerTorrentsOrfaos, ct);
        public Task<Ace.Domain.ResultadoLimpezaSobrasDisco> LimparSobrasDiscoAsync(bool incluirSobrasTemp, bool incluirOrfaosBiblioteca, bool removerTorrentsOrfaos = true, CancellationToken ct = default) => inner.LimparSobrasDiscoAsync(incluirSobrasTemp, incluirOrfaosBiblioteca, removerTorrentsOrfaos, ct);
        public bool PossuiArquivosParaMigrar(string pastaOrigem) => inner.PossuiArquivosParaMigrar(pastaOrigem);
        public Task<Ace.Domain.ResultadoMigracaoBiblioteca> MigrarTempDownloadsLegadoAsync(CancellationToken ct = default) => inner.MigrarTempDownloadsLegadoAsync(ct);
        public Ace.Domain.ResultadoMigracaoBiblioteca AvaliarMigracaoBiblioteca(string novaPasta) => inner.AvaliarMigracaoBiblioteca(novaPasta);
        public Task<Ace.Domain.ResultadoMigracaoBiblioteca> MigrarBibliotecaAsync(string novaPasta, CancellationToken ct = default) => inner.MigrarBibliotecaAsync(novaPasta, ct);
        public Task<(int Removidos, long BytesLiberados, string Mensagem)> LimparAssistidosObraAsync(int anilistId, CancellationToken ct = default) => inner.LimparAssistidosObraAsync(anilistId, ct);
        public Task<(int Removidos, long BytesLiberados, string Mensagem)> LimparTodosAssistidosAsync(CancellationToken ct = default) => inner.LimparTodosAssistidosAsync(ct);
        public bool AbrirPastaBiblioteca(int? anilistId = null) => inner.AbrirPastaBiblioteca(anilistId);
        public DiagnosticoFerramentasDto DetectarFerramentas() => inner.DetectarFerramentas();
        public Task<Ace.Ports.ResultadoVerificacaoAtualizacao> VerificarAtualizacaoAceAsync(CancellationToken ct = default) => inner.VerificarAtualizacaoAceAsync(ct);
        public Task<Ace.Ports.ResultadoVerificacaoAtualizacao> VerificarAtualizacaoTradutorAsync(CancellationToken ct = default) => inner.VerificarAtualizacaoTradutorAsync(ct);
        public Task<Ace.Ports.PlanoAplicacaoAtualizacao> PrepararAtualizacaoAceAsync(Ace.Ports.ResultadoVerificacaoAtualizacao resultado, Action<double, string>? aoProgredir = null, CancellationToken ct = default) => inner.PrepararAtualizacaoAceAsync(resultado, aoProgredir, ct);
        public bool AplicarAtualizacaoAce(Ace.Ports.PlanoAplicacaoAtualizacao plano) => inner.AplicarAtualizacaoAce(plano);
        public Task<string> BaixarTradutorPortatilAsync(Action<double, string>? aoProgredir = null, CancellationToken ct = default) => inner.BaixarTradutorPortatilAsync(aoProgredir, ct);
        public Task<string> BaixarMpchcPortatilAsync(Action<double, string>? aoProgredir = null, CancellationToken ct = default) => inner.BaixarMpchcPortatilAsync(aoProgredir, ct);
        public Task<bool> InstalarViaWingetAsync(string ferramenta, CancellationToken ct = default) => inner.InstalarViaWingetAsync(ferramenta, ct);
        public Task<string> AtualizarTradutorAsync(Action<double, string>? aoProgredir = null, CancellationToken ct = default) => inner.AtualizarTradutorAsync(aoProgredir, ct);
        public Task<(bool Sucesso, string Mensagem)> PrepararTudoAutomaticamenteAsync(Action<double, string>? aoProgredir = null, CancellationToken ct = default) => inner.PrepararTudoAutomaticamenteAsync(aoProgredir, ct);
        public SystemStatusDto ObterStatusSistema() => inner.ObterStatusSistema();
        public string ObterTemaAtual() => inner.ObterTemaAtual();
        public void SalvarTema(string tema) => inner.SalvarTema(tema);
        public Ace.Ports.ConfiguracaoSistema ObterConfiguracaoAtual() => inner.ObterConfiguracaoAtual();
        public void SalvarConfiguracao(Ace.Ports.ConfiguracaoSistema novaConfig) => inner.SalvarConfiguracao(novaConfig);
        public Task<Ace.Domain.DiagnosticoConexaoDownloader> TestarConexaoQbAsync(CancellationToken ct = default) => inner.TestarConexaoQbAsync(ct);
        public Task<Ace.Domain.DiagnosticoConexaoDownloader> TestarConexaoQbAsync(Ace.Ports.ConfiguracaoSistema configTransitoria, CancellationToken ct = default) => inner.TestarConexaoQbAsync(configTransitoria, ct);
        public Task<(bool Iniciado, string Mensagem)> IniciarQbGerenciadoAsync(CancellationToken ct = default) => inner.IniciarQbGerenciadoAsync(ct);
        public string ObterNivelLog() => inner.ObterNivelLog();
        public void DefinirNivelLog(string nivel) => inner.DefinirNivelLog(nivel);
        public bool AbrirUrl(string url) => inner.AbrirUrl(url);
        public bool AbrirPastaLogs() => inner.AbrirPastaLogs();
        public bool AbrirPastaBanco() => inner.AbrirPastaBanco();
        public bool AbrirPastaCache() => inner.AbrirPastaCache();
        public DiagnosticoAmbienteDto ColetarDiagnosticoAmbiente() => inner.ColetarDiagnosticoAmbiente();
        public ResultadoLimpezaCacheDevDto LimparCachesTemporadaESinopses() => inner.LimparCachesTemporadaESinopses();
        public void AlternarScheduler(bool ativo) => inner.AlternarScheduler(ativo);
        public IReadOnlyList<string> ObterLogsRecentes() => inner.ObterLogsRecentes();
    }

    private sealed class ControladorSinopseFalhaFake(IAppControllerPort inner) : IAppControllerPort
    {
        private bool _falhouPrimeiro;
        public event Action<string>? LogEmitido { add => inner.LogEmitido += value; remove => inner.LogEmitido -= value; }
        public event Action<(int Buscados, int Processados)>? CicloConcluido { add => inner.CicloConcluido += value; remove => inner.CicloConcluido -= value; }
        public event Action? EstadoAtualizado { add => inner.EstadoAtualizado += value; remove => inner.EstadoAtualizado -= value; }
        public bool InicializacaoInicialConcluida => inner.InicializacaoInicialConcluida;
        public void Iniciar() => inner.Iniciar();
        public Task<IReadOnlyList<AnimeSeasonCardDto>> CarregarTemporadaCacheAsync(CancellationToken ct = default) => inner.CarregarTemporadaCacheAsync(ct);
        public Task<IReadOnlyList<AnimeSeasonCardDto>> SincronizarTemporadaAsync(CancellationToken ct = default) => inner.SincronizarTemporadaAsync(ct);
        public Task<IReadOnlyList<AnimeSeasonCardDto>> SincronizarTemporadaAsync(string? season, int? year, CancellationToken ct = default) => inner.SincronizarTemporadaAsync(season, year, ct);
        public Task<IReadOnlyList<AnimeSeasonCardDto>> SincronizarTemporadaAsync(string? season, int? year, bool forcarRede, CancellationToken ct = default) => inner.SincronizarTemporadaAsync(season, year, forcarRede, ct);
        public Task<IReadOnlyList<AnimeSeasonCardDto>> BuscarAnimesGlobalAsync(string query, int page = 1, CancellationToken ct = default) => inner.BuscarAnimesGlobalAsync(query, page, ct);
        public Task<string?> TraduzirSinopseAsync(int anilistId, string sinopseOriginal, CancellationToken ct = default)
        {
            if (!_falhouPrimeiro) { _falhouPrimeiro = true; throw new InvalidOperationException("falha tradutor item 1"); }
            return Task.FromResult<string?>($"[PT] {sinopseOriginal}");
        }
        public Task<string?> BaixarCapaAsync(int anilistId, string? coverUrl, CancellationToken ct = default) => inner.BaixarCapaAsync(anilistId, coverUrl, ct);
        public IReadOnlyList<TrackedAnimeDto> ListarWatchlistSnapshot() => inner.ListarWatchlistSnapshot();
        public Task AdicionarAWatchlistAsync(int anilistId, CancellationToken ct = default) => inner.AdicionarAWatchlistAsync(anilistId, ct);
        public Task AdicionarAWatchlistAsync(int anilistId, Ace.Domain.SearchProfile perfilInicial, CancellationToken ct = default) => inner.AdicionarAWatchlistAsync(anilistId, perfilInicial, ct);
        public Task RemoverDaWatchlistAsync(int anilistId, CancellationToken ct = default) => inner.RemoverDaWatchlistAsync(anilistId, ct);
        public bool AtualizarPerfilBusca(int anilistId, Ace.Domain.SearchProfile novoPerfil) => inner.AtualizarPerfilBusca(anilistId, novoPerfil);
        public IReadOnlySet<int> ObterAnimesRecolhidos() => inner.ObterAnimesRecolhidos();
        public void SalvarAnimesRecolhidos(IEnumerable<int> ids) => inner.SalvarAnimesRecolhidos(ids);
        public Task<Ace.Domain.ResultadoReconciliacaoBatch> ReconciliarBatchObraAsync(int anilistId, string? pastaExtra = null, CancellationToken ct = default) => inner.ReconciliarBatchObraAsync(anilistId, pastaExtra, ct);
        public Task ExecutarCicloAgoraAsync(CancellationToken ct = default) => inner.ExecutarCicloAgoraAsync(ct);
        public Task BuscarEpisodioManualAsync(string episodeId, CancellationToken ct = default) => inner.BuscarEpisodioManualAsync(episodeId, ct);
        public Task ReproduzirEpisodioAsync(string episodeId, CancellationToken ct = default) => inner.ReproduzirEpisodioAsync(episodeId, ct);
        public Task ReproduzirEpisodioAsync(string episodeId, bool fromBeginning, CancellationToken ct = default) => inner.ReproduzirEpisodioAsync(episodeId, fromBeginning, ct);
        public Task AlternarAssistidoAsync(string episodeId, bool watched, CancellationToken ct = default) => inner.AlternarAssistidoAsync(episodeId, watched, ct);
        public Task<(bool Concluido, bool Excluido, string Mensagem)> ConcluirEpisodioAsync(string episodeId, bool excluirVideo, bool sempreExcluir = false, CancellationToken ct = default) => inner.ConcluirEpisodioAsync(episodeId, excluirVideo, sempreExcluir, ct);
        public bool AbrirPastaEpisodio(string episodeId) => inner.AbrirPastaEpisodio(episodeId);
        public Task ResetarErroEpisodioAsync(string episodeId, CancellationToken ct = default) => inner.ResetarErroEpisodioAsync(episodeId, ct);
        public Task<IReadOnlyList<ReleaseCandidateItemDto>> ListarCandidatosEpisodioAsync(string episodeId, CancellationToken ct = default) => inner.ListarCandidatosEpisodioAsync(episodeId, ct);
        public Task EnfileirarReleaseManualAsync(string episodeId, Ace.Domain.ReleaseCandidate candidato, CancellationToken ct = default) => inner.EnfileirarReleaseManualAsync(episodeId, candidato, ct);
        public Task ForcarTraducaoEpisodioAsync(string episodeId, CancellationToken ct = default) => inner.ForcarTraducaoEpisodioAsync(episodeId, ct);
        public Task<(Ace.Domain.ReleaseCandidate? Candidato, string? Erro)> BuscarCandidatoSubstituicaoPtAsync(string episodeId, CancellationToken ct = default) => inner.BuscarCandidatoSubstituicaoPtAsync(episodeId, ct);
        public Task<(bool Iniciado, string Mensagem)> ConfirmarSubstituicaoPtAsync(string episodeId, Ace.Domain.ReleaseCandidate candidato, CancellationToken ct = default) => inner.ConfirmarSubstituicaoPtAsync(episodeId, candidato, ct);
        public Task<(bool Iniciado, string Mensagem)> BuscarEIniciarSubstituicaoPtAsync(string episodeId, CancellationToken ct = default) => inner.BuscarEIniciarSubstituicaoPtAsync(episodeId, ct);
        public Task CancelarSubstituicaoPtAsync(string episodeId, CancellationToken ct = default) => inner.CancelarSubstituicaoPtAsync(episodeId, ct);
        public Task<Ace.Domain.ResultadoOtimizacaoBiblioteca> OtimizarHardlinksAsync(CancellationToken ct = default) => inner.OtimizarHardlinksAsync(ct);
        public Task<Ace.Domain.DiagnosticoArmazenamentoDisco> InspecionarArmazenamentoAsync(CancellationToken ct = default) => inner.InspecionarArmazenamentoAsync(ct);
        public Task<Ace.Domain.ResultadoLimpezaSobrasDisco> LimparSobrasDiscoAsync(bool removerTorrentsOrfaos = true, CancellationToken ct = default) => inner.LimparSobrasDiscoAsync(removerTorrentsOrfaos, ct);
        public Task<Ace.Domain.ResultadoLimpezaSobrasDisco> LimparSobrasDiscoAsync(bool incluirSobrasTemp, bool incluirOrfaosBiblioteca, bool removerTorrentsOrfaos = true, CancellationToken ct = default) => inner.LimparSobrasDiscoAsync(incluirSobrasTemp, incluirOrfaosBiblioteca, removerTorrentsOrfaos, ct);
        public bool PossuiArquivosParaMigrar(string pastaOrigem) => inner.PossuiArquivosParaMigrar(pastaOrigem);
        public Task<Ace.Domain.ResultadoMigracaoBiblioteca> MigrarTempDownloadsLegadoAsync(CancellationToken ct = default) => inner.MigrarTempDownloadsLegadoAsync(ct);
        public Ace.Domain.ResultadoMigracaoBiblioteca AvaliarMigracaoBiblioteca(string novaPasta) => inner.AvaliarMigracaoBiblioteca(novaPasta);
        public Task<Ace.Domain.ResultadoMigracaoBiblioteca> MigrarBibliotecaAsync(string novaPasta, CancellationToken ct = default) => inner.MigrarBibliotecaAsync(novaPasta, ct);
        public Task<(int Removidos, long BytesLiberados, string Mensagem)> LimparAssistidosObraAsync(int anilistId, CancellationToken ct = default) => inner.LimparAssistidosObraAsync(anilistId, ct);
        public Task<(int Removidos, long BytesLiberados, string Mensagem)> LimparTodosAssistidosAsync(CancellationToken ct = default) => inner.LimparTodosAssistidosAsync(ct);
        public bool AbrirPastaBiblioteca(int? anilistId = null) => inner.AbrirPastaBiblioteca(anilistId);
        public DiagnosticoFerramentasDto DetectarFerramentas() => inner.DetectarFerramentas();
        public Task<Ace.Ports.ResultadoVerificacaoAtualizacao> VerificarAtualizacaoAceAsync(CancellationToken ct = default) => inner.VerificarAtualizacaoAceAsync(ct);
        public Task<Ace.Ports.ResultadoVerificacaoAtualizacao> VerificarAtualizacaoTradutorAsync(CancellationToken ct = default) => inner.VerificarAtualizacaoTradutorAsync(ct);
        public Task<Ace.Ports.PlanoAplicacaoAtualizacao> PrepararAtualizacaoAceAsync(Ace.Ports.ResultadoVerificacaoAtualizacao resultado, Action<double, string>? aoProgredir = null, CancellationToken ct = default) => inner.PrepararAtualizacaoAceAsync(resultado, aoProgredir, ct);
        public bool AplicarAtualizacaoAce(Ace.Ports.PlanoAplicacaoAtualizacao plano) => inner.AplicarAtualizacaoAce(plano);
        public Task<string> BaixarTradutorPortatilAsync(Action<double, string>? aoProgredir = null, CancellationToken ct = default) => inner.BaixarTradutorPortatilAsync(aoProgredir, ct);
        public Task<string> BaixarMpchcPortatilAsync(Action<double, string>? aoProgredir = null, CancellationToken ct = default) => inner.BaixarMpchcPortatilAsync(aoProgredir, ct);
        public Task<bool> InstalarViaWingetAsync(string ferramenta, CancellationToken ct = default) => inner.InstalarViaWingetAsync(ferramenta, ct);
        public Task<string> AtualizarTradutorAsync(Action<double, string>? aoProgredir = null, CancellationToken ct = default) => inner.AtualizarTradutorAsync(aoProgredir, ct);
        public Task<(bool Sucesso, string Mensagem)> PrepararTudoAutomaticamenteAsync(Action<double, string>? aoProgredir = null, CancellationToken ct = default) => inner.PrepararTudoAutomaticamenteAsync(aoProgredir, ct);
        public SystemStatusDto ObterStatusSistema() => inner.ObterStatusSistema();
        public string ObterTemaAtual() => inner.ObterTemaAtual();
        public void SalvarTema(string tema) => inner.SalvarTema(tema);
        public Ace.Ports.ConfiguracaoSistema ObterConfiguracaoAtual() => inner.ObterConfiguracaoAtual();
        public void SalvarConfiguracao(Ace.Ports.ConfiguracaoSistema novaConfig) => inner.SalvarConfiguracao(novaConfig);
        public Task<Ace.Domain.DiagnosticoConexaoDownloader> TestarConexaoQbAsync(CancellationToken ct = default) => inner.TestarConexaoQbAsync(ct);
        public Task<Ace.Domain.DiagnosticoConexaoDownloader> TestarConexaoQbAsync(Ace.Ports.ConfiguracaoSistema configTransitoria, CancellationToken ct = default) => inner.TestarConexaoQbAsync(configTransitoria, ct);
        public Task<(bool Iniciado, string Mensagem)> IniciarQbGerenciadoAsync(CancellationToken ct = default) => inner.IniciarQbGerenciadoAsync(ct);
        public string ObterNivelLog() => inner.ObterNivelLog();
        public void DefinirNivelLog(string nivel) => inner.DefinirNivelLog(nivel);
        public bool AbrirUrl(string url) => inner.AbrirUrl(url);
        public bool AbrirPastaLogs() => inner.AbrirPastaLogs();
        public bool AbrirPastaBanco() => inner.AbrirPastaBanco();
        public bool AbrirPastaCache() => inner.AbrirPastaCache();
        public DiagnosticoAmbienteDto ColetarDiagnosticoAmbiente() => inner.ColetarDiagnosticoAmbiente();
        public ResultadoLimpezaCacheDevDto LimparCachesTemporadaESinopses() => inner.LimparCachesTemporadaESinopses();
        public void AlternarScheduler(bool ativo) => inner.AlternarScheduler(ativo);
        public IReadOnlyList<string> ObterLogsRecentes() => inner.ObterLogsRecentes();
    }
}
