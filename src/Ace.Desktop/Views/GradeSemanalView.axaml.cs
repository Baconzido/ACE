using Ace.Domain;
using Ace.Presentation;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;

namespace Ace.Desktop.Views;

/// <summary>Painel da Grade Semanal em grade de 2 colunas com diff leve, filtros, debounce e paginação.</summary>
public sealed partial class GradeSemanalView : UserControl
{
    private readonly List<Button> _botoesDias = [];
    private readonly IReadOnlyList<int> _anos = ProfileOptions.ObterAnosTemporada();
    private readonly DispatcherTimer _debounceBusca;
    private MainWindowViewModel? _vm;
    private string _assinaturaUltimaGrade = string.Empty;
    private bool _atualizando;
    private bool _restaurandoBusca;

    public GradeSemanalView()
    {
        InitializeComponent();
        _debounceBusca = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        _debounceBusca.Tick += (_, _) =>
        {
            _debounceBusca.Stop();
            var texto = TxtBuscaGrade.Text ?? string.Empty;
            if (EasterEggSearchDetector.EhGatilhoDoom(texto))
            {
                _ = AbrirEasterEggAsync(texto);
                return;
            }
            if (_vm is not null) { _vm.TextoBuscaGrade = texto; }
        };
    }

    public void Vincular(MainWindowViewModel vm)
    {
        _vm = vm;
        _atualizando = true;
        try
        {
            ComboTrimestre.ItemsSource = ProfileOptions.EstacoesTrimestrePt.Select(e => e.Rotulo).ToArray();
            var idxEst = ProfileOptions.EstacoesTrimestrePt.ToList().FindIndex(e => e.Chave == vm.Grade.EstacaoSelecionada);
            ComboTrimestre.SelectedIndex = idxEst >= 0 ? idxEst : 0;

            ComboAno.ItemsSource = _anos;
            var idxAno = _anos.ToList().FindIndex(a => a == vm.Grade.AnoSelecionado);
            ComboAno.SelectedIndex = idxAno >= 0 ? idxAno : 0;

            var opcoesOrd = SeasonGridState.OpcoesOrdenacao.ToArray();
            ComboOrdenacaoGrade.ItemsSource = opcoesOrd.Select(o => o.Rotulo).ToArray();
            ComboOrdenacaoGrade.SelectedIndex = 0;

            PainelDias.Children.Clear();
            _botoesDias.Clear();
            for (var i = 0; i < SeasonGridState.OpcoesDiaSemana.Count; i++)
            {
                var indice = i;
                var btn = new Button
                {
                    Content = SeasonGridState.OpcoesDiaSemana[i],
                    Tag = indice,
                    Padding = new Thickness(9, 5),
                };
                btn.Click += (_, _) => { if (_vm is not null) { _vm.DiaSelecionado = indice; } };
                PainelDias.Children.Add(btn);
                _botoesDias.Add(btn);
            }
        }
        finally
        {
            _atualizando = false;
        }

        Sincronizar(vm);
    }

    public void Sincronizar(MainWindowViewModel vm)
    {
        var itens = vm.GradeFiltrada;
        TxtContagemGrade.Text = AnimeCardPresenter.FormatarEscopo(
            itens.Count,
            vm.Grade.TotalFiltrados,
            vm.Grade.TotalBruto,
            vm.DiaSelecionado,
            vm.TextoBuscaGrade,
            vm.Grade.EstacaoSelecionada,
            vm.Grade.AnoSelecionado);

        var vazio = itens.Count == 0 && !vm.Ocupado;
        PainelEstadoVazioGrade.IsVisible = vazio;
        ScrollGrade.IsVisible = !vazio;

        var assinatura = GerarAssinaturaGrade(vm, itens);
        if (!string.Equals(assinatura, _assinaturaUltimaGrade, StringComparison.Ordinal))
        {
            _assinaturaUltimaGrade = assinatura;
            ListaGrade.ItemsSource = itens;
        }

        BtnCarregarMais.IsVisible = vm.Grade.TemMaisParaCarregar;
        BtnCarregarMais.Content = vm.Grade.BotaoCarregarMaisTexto;
        BtnLimparBuscaGrade.IsVisible = !string.IsNullOrEmpty(TxtBuscaGrade.Text);

        var destaque = Brush.Parse(vm.PaletaAtual.DestaquePrimario);
        var textoDestaque = Brush.Parse(vm.PaletaAtual.TextoEmDestaque);
        var textoNormal = Brush.Parse(vm.PaletaAtual.TextoPrimario);
        for (var i = 0; i < _botoesDias.Count; i++)
        {
            var ativo = i == vm.DiaSelecionado;
            _botoesDias[i].Background = ativo ? destaque : Brushes.Transparent;
            _botoesDias[i].Foreground = ativo ? textoDestaque : textoNormal;
            _botoesDias[i].FontWeight = ativo ? FontWeight.Bold : FontWeight.Normal;
        }
    }

    public void FocarBusca() => TxtBuscaGrade.Focus();

    public void LimparBusca()
    {
        _debounceBusca.Stop();
        TxtBuscaGrade.Text = string.Empty;
        BtnLimparBuscaGrade.IsVisible = false;
        if (_vm is not null) { _vm.TextoBuscaGrade = string.Empty; }
    }

    private static string GerarAssinaturaGrade(MainWindowViewModel vm, IReadOnlyList<AnimeSeasonCardDto> itens)
    {
        var partes = itens.Select(c =>
            $"{c.AnilistId}:{(c.IsTracked ? 1 : 0)}:{(c.SynopsisExpanded ? 1 : 0)}:{(string.IsNullOrWhiteSpace(c.CoverLocalPath) ? 0 : 1)}:{c.TranslatedSynopsis?.Length ?? 0}:{c.NextEpisodeNumber ?? 0}:{(c.IsDelayed ? 1 : 0)}:{(c.ShowDevMetadata ? 1 : 0)}");
        return $"{vm.Grade.EstacaoSelecionada}|{vm.Grade.AnoSelecionado}|{vm.DiaSelecionado}|{vm.TextoBuscaGrade}|{vm.OrdenacaoGrade}|{vm.OcultarNaWatchlist}|{vm.TemaAtual}|{string.Join('|', partes)}";
    }
}
