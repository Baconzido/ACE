using System.ComponentModel;
using Ace.Domain;
using Ace.Ports;
using Ace.Presentation.ViewModels;

namespace Ace.Presentation;

/// <summary>ViewModel coordenador principal Zero-GUI compondo Grade, Watchlist e Rodapé.</summary>
public sealed partial class MainWindowViewModel : ViewModelBase, IDisposable
{
    private readonly IAppControllerPort _controller;
    private readonly IInterfaceGraficaPort _gui;
    private readonly Lock _sinopseCtsLock = new();
    private CancellationTokenSource? _sinopsesCts;
    private int _operacoesOcupadas;
    private bool _disposed;
    private string _abaAtiva = "grade";
    private string _temaAtual;
    private ThemePalette _paletaAtual;
    private SystemStatusDto _statusSistema;
    private SidebarCountersDto _contadores = new(0, 0, 0, 0);
    private ResultadoVerificacaoAtualizacao? _atualizacaoDisponivel;
    private long _syncSeq;

    public MainWindowViewModel(
        IAppControllerPort controller,
        IInterfaceGraficaPort gui,
        bool modoMock = false,
        TimeProvider? timeProvider = null)
    {
        _controller = controller ?? throw new ArgumentNullException(nameof(controller));
        _gui = gui ?? throw new ArgumentNullException(nameof(gui));
        ModoMock = modoMock;
        Grade = new GradeSemanalViewModel(timeProvider);

        _temaAtual = ThemeTokens.ResolverChaveTema(controller.ObterTemaAtual());
        _paletaAtual = ThemeTokens.ObterPaleta(_temaAtual);
        _statusSistema = controller.ObterStatusSistema();
        Rodape.DefinirDevMode(DevMode);
        Grade.DefinirDevMode(DevMode);
        Watchlist.DefinirDevMode(DevMode);
        Rodape.DefinirLogs(controller.ObterLogsRecentes());

        Grade.PropertyChanged += OnGradePropertyChanged;
        Watchlist.PropertyChanged += OnWatchlistPropertyChanged;
        Rodape.PropertyChanged += OnRodapePropertyChanged;

        _controller.LogEmitido += OnControllerLogEmitido;
        _controller.CicloConcluido += OnControllerCicloConcluido;
        _controller.EstadoAtualizado += OnControllerEstadoAtualizado;
    }

    public GradeSemanalViewModel Grade { get; }
    public WatchlistViewModel Watchlist { get; } = new();
    public RodapeConsoleViewModel Rodape { get; } = new();
    public IAppControllerPort Controller => _controller;
    public IInterfaceGraficaPort Gui => _gui;
    public bool DevMode => _controller.ObterConfiguracaoAtual().DevMode;
    public bool ModoMock { get; }
    public string TituloJanela => ModoMock ? "ACE — Acervo Central de Entretenimento [MODO MOCK]" : "ACE — Acervo Central de Entretenimento";

    public string AbaAtiva
    {
        get => _abaAtiva;
        set
        {
            if (SetField(ref _abaAtiva, value))
            {
                Watchlist.ModoAtivo = value is WatchlistState.ModoEmAndamento or WatchlistState.ModoDownloads ? value : WatchlistState.ModoTodos;
            }
        }
    }

    public int DiaSelecionado { get => Grade.DiaSelecionado; set => Grade.DiaSelecionado = value; }
    public string TextoBuscaGrade { get => Grade.TextoBusca; set => Grade.TextoBusca = value; }
    public bool OcultarNaWatchlist { get => Grade.OcultarNaWatchlist; set => Grade.OcultarNaWatchlist = value; }
    public string OrdenacaoGrade { get => Grade.Ordenacao; set => Grade.Ordenacao = value; }
    public string TextoBuscaWatchlist { get => Watchlist.TextoBusca; set => Watchlist.TextoBusca = value; }
    public bool ExibirAssistidos { get => Watchlist.ExibirAssistidos; set => Watchlist.ExibirAssistidos = value; }

    public string TemaAtual { get => _temaAtual; private set => SetField(ref _temaAtual, value); }
    public ThemePalette PaletaAtual { get => _paletaAtual; private set => SetField(ref _paletaAtual, value); }
    public SystemStatusDto StatusSistema { get => _statusSistema; private set => SetField(ref _statusSistema, value); }
    public SidebarCountersDto Contadores { get => _contadores; private set => SetField(ref _contadores, value); }
    public ResultadoVerificacaoAtualizacao? AtualizacaoDisponivel { get => _atualizacaoDisponivel; private set => SetField(ref _atualizacaoDisponivel, value); }

    public IReadOnlyList<AnimeSeasonCardDto> GradeFiltrada => Grade.Filtrada;
    public string ContagemGradeTexto => Grade.ContagemTexto;
    public IReadOnlyList<TrackedAnimeDto> WatchlistFiltrada => Watchlist.Filtrada;
    public EstadoVazioWatchlistVm EstadoVazioWatchlist => Watchlist.EstadoVazio;
    public IReadOnlyList<string> Logs => Rodape.LogsVisiveis;
    public bool Ocupado => Rodape.Ocupado;
    public string MensagemStatus => Rodape.MensagemStatus;
    public string StatusCicloTexto => Rodape.StatusCicloTexto;
    public bool ConsoleExpandido => Rodape.ConsoleExpandido;
    public bool InicializacaoInicialConcluida => _controller.InicializacaoInicialConcluida;

    public async Task InicializarAsync(CancellationToken ct = default)
    {
        using var escopo = IniciarOperacaoOcupada();
        try
        {
            _controller.Iniciar();
            var cache = await _controller.CarregarTemporadaCacheAsync(ct).ConfigureAwait(false);
            AnimeSeasonCardDto[] visiveis = [];
            _gui.Dispatch(() =>
            {
                Grade.DefinirDadosBrutos(cache, selecionarDiaInicial: true);
                visiveis = Grade.Filtrada.ToArray();
                RecarregarSnapshot();
            });
            if (cache.Count == 0 && !ModoMock) { await SincronizarTemporadaAsync(ct).ConfigureAwait(false); }
            else if (_controller.ObterConfiguracaoAtual().AutoTranslateSynopses && visiveis.Length > 0) { DispararTraducaoSinopsesEmSegundoPlano(visiveis, ct); }
            if (!ModoMock && _controller.ObterConfiguracaoAtual().VerificarAtualizacoesAuto) { _ = VerificarAtualizacaoSilenciosaAsync(ct); }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { _gui.Dispatch(() => Rodape.MensagemStatus = $"Falha ao inicializar: {ex.Message}"); }
    }

    public void RecarregarSnapshot()
    {
        var dev = DevMode;
        var wl = _controller.ListarWatchlistSnapshot();
        Rodape.DefinirDevMode(dev);
        Grade.DefinirDevMode(dev);
        Watchlist.DefinirDevMode(dev);
        if (!dev && AbaAtiva == "sistema") { AbaAtiva = "grade"; }
        Watchlist.DefinirDadosBrutos(wl);
        StatusSistema = _controller.ObterStatusSistema();
        Rodape.DefinirLogs(_controller.ObterLogsRecentes());
        Contadores = PresentationMappers.CalcularContadoresSidebar(Grade.TotalBruto, wl);
        RaisePropertyChanged(nameof(DevMode));
        RaisePropertyChanged(nameof(InicializacaoInicialConcluida));
    }

    public void Dispose()
    {
        if (_disposed) { return; }
        _disposed = true;
        _controller.LogEmitido -= OnControllerLogEmitido;
        _controller.CicloConcluido -= OnControllerCicloConcluido;
        _controller.EstadoAtualizado -= OnControllerEstadoAtualizado;
        Grade.PropertyChanged -= OnGradePropertyChanged;
        Watchlist.PropertyChanged -= OnWatchlistPropertyChanged;
        Rodape.PropertyChanged -= OnRodapePropertyChanged;
        lock (_sinopseCtsLock) { _sinopsesCts?.Cancel(); _sinopsesCts?.Dispose(); _sinopsesCts = null; }
    }

    private void OnControllerLogEmitido(string linha) { if (!_disposed) { _gui.Dispatch(() => Rodape.RegistrarLinha(linha)); } }
    private void OnControllerCicloConcluido((int Buscados, int Processados) resumo) { if (!_disposed) { _gui.Dispatch(() => Rodape.RegistrarCicloConcluido(resumo.Buscados, resumo.Processados)); } }
    private void OnControllerEstadoAtualizado() { if (!_disposed) { _gui.Dispatch(RecarregarSnapshot); } }

    private void OnGradePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case null or "": RepassarSubViewModel(nameof(GradeFiltrada), nameof(ContagemGradeTexto), nameof(DiaSelecionado)); break;
            case nameof(GradeSemanalViewModel.Filtrada): RaisePropertyChanged(nameof(GradeFiltrada)); break;
            case nameof(GradeSemanalViewModel.ContagemTexto): RaisePropertyChanged(nameof(ContagemGradeTexto)); break;
            case nameof(GradeSemanalViewModel.DiaSelecionado): RaisePropertyChanged(nameof(DiaSelecionado)); break;
            case nameof(GradeSemanalViewModel.TextoBusca): RaisePropertyChanged(nameof(TextoBuscaGrade)); break;
            case nameof(GradeSemanalViewModel.OcultarNaWatchlist): RaisePropertyChanged(nameof(OcultarNaWatchlist)); break;
            case nameof(GradeSemanalViewModel.Ordenacao): RaisePropertyChanged(nameof(OrdenacaoGrade)); break;
        }
    }

    private void OnWatchlistPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case null or "": RepassarSubViewModel(nameof(WatchlistFiltrada), nameof(EstadoVazioWatchlist)); break;
            case nameof(WatchlistViewModel.Filtrada): RaisePropertyChanged(nameof(WatchlistFiltrada)); break;
            case nameof(WatchlistViewModel.EstadoVazio): RaisePropertyChanged(nameof(EstadoVazioWatchlist)); break;
            case nameof(WatchlistViewModel.TextoBusca): RaisePropertyChanged(nameof(TextoBuscaWatchlist)); break;
            case nameof(WatchlistViewModel.ExibirAssistidos): RaisePropertyChanged(nameof(ExibirAssistidos)); break;
        }
    }

    private void OnRodapePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case null or "": RepassarSubViewModel(nameof(Logs), nameof(MensagemStatus), nameof(Ocupado), nameof(StatusCicloTexto), nameof(ConsoleExpandido)); break;
            case nameof(RodapeConsoleViewModel.LogsVisiveis): RaisePropertyChanged(nameof(Logs)); break;
            case nameof(RodapeConsoleViewModel.MensagemStatus): RaisePropertyChanged(nameof(MensagemStatus)); break;
            case nameof(RodapeConsoleViewModel.Ocupado): RaisePropertyChanged(nameof(Ocupado)); break;
            case nameof(RodapeConsoleViewModel.StatusCicloTexto): RaisePropertyChanged(nameof(StatusCicloTexto)); break;
            case nameof(RodapeConsoleViewModel.ConsoleExpandido): RaisePropertyChanged(nameof(ConsoleExpandido)); break;
        }
    }

    private void RepassarSubViewModel(params string[] nomes) { foreach (var n in nomes) { RaisePropertyChanged(n); } }

    private IDisposable IniciarOperacaoOcupada(string? mensagemInicial = null)
    {
        var ativos = Interlocked.Increment(ref _operacoesOcupadas);
        _gui.Dispatch(() =>
        {
            if (ativos > 0) { Rodape.Ocupado = true; }
            if (mensagemInicial is not null) { Rodape.MensagemStatus = mensagemInicial; }
        });
        return new EscopoOperacaoOcupada(this);
    }

    private sealed class EscopoOperacaoOcupada(MainWindowViewModel vm) : IDisposable
    {
        private int _liberado;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _liberado, 1) != 0) { return; }
            var restantes = Interlocked.Decrement(ref vm._operacoesOcupadas);
            if (restantes <= 0) { vm._gui.Dispatch(() => vm.Rodape.Ocupado = false); }
        }
    }
}
