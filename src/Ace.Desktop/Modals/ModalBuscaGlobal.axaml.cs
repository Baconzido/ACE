using Ace.Desktop.Infra;
using Ace.Presentation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace Ace.Desktop.Modals;

/// <summary>Modal de busca global no AniList com debounce de 350ms, paginação e edição segura.</summary>
public sealed partial class ModalBuscaGlobal : Window
{
    private readonly MainWindowViewModel _vm;
    private readonly List<AnimeSeasonCardDto> _resultados = [];
    private readonly CancellationTokenSource _modalCts = new();
    private CancellationTokenSource? _debounceCts;
    private int _paginaAtual = 1;
    private string _ultimoTermoValido = string.Empty;
    private bool _restaurandoTexto;
    private bool _fechando;
    private long _buscaSeq;

    public ModalBuscaGlobal() : this(new MainWindowViewModel(new MockAppController(), new AvaloniaUiDispatcher(null), true))
    {
    }

    public ModalBuscaGlobal(MainWindowViewModel vm, Window? owner = null, string? termoInicial = null)
    {
        _vm = vm ?? throw new ArgumentNullException(nameof(vm));
        InitializeComponent();
        HerdarRecursosTema(owner);
        Closing += OnModalClosing;
        AtualizarBotoesPagina();
        var termo = (termoInicial ?? string.Empty).Trim();
        if (termo.Length >= 2)
        {
            TxtBusca.Text = termo;
            _ = ExecutarBuscaAsync();
        }
    }

    private void OnModalClosing(object? sender, WindowClosingEventArgs e)
    {
        _fechando = true;
        _debounceCts?.Cancel();
        _debounceCts?.Dispose();
        _debounceCts = null;
        _modalCts.Cancel();
        _modalCts.Dispose();
    }

    private void HerdarRecursosTema(Window? owner)
    {
        if (owner is null) { return; }
        foreach (var (k, v) in owner.Resources) { Resources[k] = v; }
        FontFamily = owner.FontFamily;
    }

    private void OnBuscaTextChanged(object? sender, TextChangedEventArgs e)
    {
        if (_restaurandoTexto || _fechando) { return; }
        _paginaAtual = 1;
        AgendarBuscaComDebounce();
    }

    private void OnBuscaKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) { return; }
        e.Handled = true;
        _debounceCts?.Cancel();
        _paginaAtual = 1;
        _ = ExecutarBuscaAsync();
    }

    private void OnBuscarAgoraClick(object? sender, RoutedEventArgs e)
    {
        _paginaAtual = 1;
        _ = ExecutarBuscaAsync();
    }

    private void OnFecharClick(object? sender, RoutedEventArgs e) => Close();

    private void OnPaginaAnteriorClick(object? sender, RoutedEventArgs e)
    {
        if (_paginaAtual > 1) { _paginaAtual--; _ = ExecutarBuscaAsync(); }
    }

    private void OnProximaPaginaClick(object? sender, RoutedEventArgs e)
    {
        _paginaAtual++;
        _ = ExecutarBuscaAsync();
    }

    private void OnAlternarWatchlistClick(object? sender, RoutedEventArgs e) => UiAsyncGuard.FireAndForget(async () =>
    {
        if (_fechando || sender is not Button { DataContext: AnimeSeasonCardDto card }) { return; }
        if (card.IsTracked)
        {
            var anime = _vm.Controller.ListarWatchlistSnapshot().FirstOrDefault(w => w.AnilistId == card.AnilistId);
            if (anime is not null) { await new ModalPerfilAnime(_vm, anime, this).ShowDialog(this).ConfigureAwait(true); }
            return;
        }
        await new ModalConfigurarAcompanhamento(_vm, card, this).ShowDialog(this).ConfigureAwait(true);
        if (_fechando) { return; }
        var adicionado = _vm.Grade.ObterCardPorId(card.AnilistId)?.IsTracked == true
            || _vm.Controller.ListarWatchlistSnapshot().Any(w => w.AnilistId == card.AnilistId);
        if (!adicionado) { return; }
        var idx = _resultados.FindIndex(r => r.AnilistId == card.AnilistId);
        if (idx >= 0) { _resultados[idx] = _resultados[idx] with { IsTracked = true }; ListaResultados.ItemsSource = _resultados.ToArray(); }
    }, msg => TxtStatus.Text = $"Falha ao atualizar Watchlist: {msg}");

    private void OnToggleSinopseClick(object? sender, RoutedEventArgs e) => UiAsyncGuard.FireAndForget(async () =>
    {
        if (_fechando || sender is not Button { DataContext: AnimeSeasonCardDto card }) { return; }
        var idx = _resultados.FindIndex(r => r.AnilistId == card.AnilistId);
        if (idx < 0) { return; }
        var expandido = !card.SynopsisExpanded;
        _resultados[idx] = _resultados[idx] with { SynopsisExpanded = expandido };
        ListaResultados.ItemsSource = _resultados.ToArray();
        if (!expandido || !string.IsNullOrWhiteSpace(card.TranslatedSynopsis) || string.IsNullOrWhiteSpace(card.SynopsisShort)) { return; }
        var pt = await _vm.Controller.TraduzirSinopseAsync(card.AnilistId, card.SynopsisShort, _modalCts.Token).ConfigureAwait(true);
        if (_fechando || _modalCts.IsCancellationRequested) { return; }
        var idxAtual = _resultados.FindIndex(r => r.AnilistId == card.AnilistId);
        if (idxAtual >= 0 && !string.IsNullOrWhiteSpace(pt)) { _resultados[idxAtual] = _resultados[idxAtual] with { TranslatedSynopsis = pt }; ListaResultados.ItemsSource = _resultados.ToArray(); }
    }, msg => TxtStatus.Text = $"Falha ao traduzir sinopse: {msg}");
}
