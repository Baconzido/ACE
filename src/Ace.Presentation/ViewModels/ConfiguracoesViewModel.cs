using Ace.Domain;
using Ace.Ports;

namespace Ace.Presentation.ViewModels;

/// <summary>ViewModel Zero-GUI do Modal de Configurações (Geral, Armazenamento, Integrações, Atalhos e Sobre).</summary>
public sealed partial class ConfiguracoesViewModel : ViewModelBase
{
    private readonly IConfiguracaoControllerPort _configCtrl;
    private readonly IAtualizacaoFerramentasControllerPort _ferramentasCtrl;
    private readonly Action<Action> _dispatchUi;
    private ConfiguracaoSistema _draft;
    private DiagnosticoFerramentasDto _ferramentas;
    private Dictionary<string, string> _atalhos;
    private string _statusIntegracoes = string.Empty;
    private string _statusAtualizacao = $"Versão atual: v{InfoVersao.Numero}";
    private double _progressoAtualizacao;
    private bool _ocupado;
    private ResultadoVerificacaoAtualizacao? _verificacaoAce;
    private ResultadoVerificacaoAtualizacao? _verificacaoTradutor;
    private PlanoAplicacaoAtualizacao? _planoAce;

    public ConfiguracoesViewModel(
        IConfiguracaoControllerPort configController,
        IArmazenamentoControllerPort armazenamentoController,
        IAtualizacaoFerramentasControllerPort ferramentasController,
        IInterfaceGraficaPort? gui = null)
    {
        _configCtrl = configController ?? throw new ArgumentNullException(nameof(configController));
        _ferramentasCtrl = ferramentasController ?? throw new ArgumentNullException(nameof(ferramentasController));
        ArgumentNullException.ThrowIfNull(armazenamentoController);
        _dispatchUi = gui is not null ? gui.Dispatch : static acao => acao();
        _draft = _configCtrl.ObterConfiguracaoAtual();
        _ferramentas = _ferramentasCtrl.DetectarFerramentas();
        _atalhos = ShortcutsCatalog.Normalizar(_draft.Shortcuts);
        Armazenamento = new ArmazenamentoViewModel(armazenamentoController, gui) { DestinoMigracao = _draft.LibraryDir };
    }

    public ConfiguracoesViewModel(IAppControllerPort controller, IInterfaceGraficaPort? gui = null)
        : this(controller, controller, controller, gui)
    {
    }

    public ArmazenamentoViewModel Armazenamento { get; }
    public ConfiguracaoSistema Draft { get => _draft; set => SetField(ref _draft, value); }
    public DiagnosticoFerramentasDto Ferramentas { get => _ferramentas; private set => SetField(ref _ferramentas, value); }
    public IReadOnlyDictionary<string, string> Atalhos => _atalhos;
    public string StatusIntegracoes { get => _statusIntegracoes; set => SetField(ref _statusIntegracoes, value); }
    public string StatusAtualizacao { get => _statusAtualizacao; set => SetField(ref _statusAtualizacao, value); }
    public double ProgressoAtualizacao { get => _progressoAtualizacao; set => SetField(ref _progressoAtualizacao, value); }
    public bool Ocupado { get => _ocupado; private set => SetField(ref _ocupado, value); }
    public ResultadoVerificacaoAtualizacao? VerificacaoAce { get => _verificacaoAce; private set => SetField(ref _verificacaoAce, value); }
    public ResultadoVerificacaoAtualizacao? VerificacaoTradutor { get => _verificacaoTradutor; private set => SetField(ref _verificacaoTradutor, value); }
    public PlanoAplicacaoAtualizacao? PlanoAce { get => _planoAce; private set => SetField(ref _planoAce, value); }
    public string VersaoTexto => InfoVersao.RotuloSobre;

    public void AtualizarDraft(Func<ConfiguracaoSistema, ConfiguracaoSistema> atualizar)
        => Draft = atualizar(Draft);

    public void DefinirAtalho(string chave, string? sequencia)
    {
        if (string.IsNullOrWhiteSpace(chave)) { return; }
        _atalhos[chave] = ShortcutsCatalog.NormalizarSequencia(sequencia);
        RaisePropertyChanged(nameof(Atalhos));
    }

    public void RestaurarAtalhosPadrao()
    {
        _atalhos = ShortcutsCatalog.CriarMapaPadrao();
        RaisePropertyChanged(nameof(Atalhos));
    }

    public void Salvar()
    {
        var consolidado = Draft with
        {
            Tema = ThemeTokens.ResolverChaveTema(Draft.Tema),
            Shortcuts = new Dictionary<string, string>(_atalhos, StringComparer.Ordinal)
        };
        _configCtrl.SalvarConfiguracao(consolidado);
        Draft = _configCtrl.ObterConfiguracaoAtual();
    }

    public void RecarregarFerramentas() => Ferramentas = _ferramentasCtrl.DetectarFerramentas();

    public bool AplicarAtualizacaoAce() => PlanoAce is not null && _ferramentasCtrl.AplicarAtualizacaoAce(PlanoAce);

    public bool AbrirUrl(string url) => _configCtrl.AbrirUrl(url);

    private void NaUi(Action acao) => _dispatchUi(acao);
}
