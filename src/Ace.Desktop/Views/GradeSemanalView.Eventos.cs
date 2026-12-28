using Ace.Desktop.Infra;
using Ace.Desktop.Modals;
using Ace.Domain;
using Ace.Presentation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace Ace.Desktop.Views;

/// <summary>Manipuladores de eventos de busca, filtros, temporada e modais da Grade Semanal.</summary>
public sealed partial class GradeSemanalView
{
    private void OnOrdenacaoGradeChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_atualizando || _vm is null || ComboOrdenacaoGrade.SelectedIndex < 0) { return; }
        var opcoes = SeasonGridState.OpcoesOrdenacao;
        if (ComboOrdenacaoGrade.SelectedIndex < opcoes.Count)
        {
            _vm.OrdenacaoGrade = opcoes[ComboOrdenacaoGrade.SelectedIndex].Chave;
        }
    }

    private void OnBuscaGradeTextChanged(object? sender, TextChangedEventArgs e)
    {
        if (_restaurandoBusca) { return; }
        var texto = TxtBuscaGrade.Text ?? string.Empty;
        BtnLimparBuscaGrade.IsVisible = !string.IsNullOrEmpty(texto);
        _debounceBusca.Stop();
        _debounceBusca.Interval = TimeSpan.FromMilliseconds(
            EasterEggSearchDetector.EhGatilhoDoom(texto) ? EasterEggSearchDetector.AtrasoConfirmacaoDebounceMs : 200);
        _debounceBusca.Start();
    }

    private void OnBuscaGradeKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || !EasterEggSearchDetector.EhGatilhoDoom(TxtBuscaGrade.Text)) { return; }
        e.Handled = true;
        _debounceBusca.Stop();
        _ = AbrirEasterEggAsync(TxtBuscaGrade.Text);
    }

    private Task AbrirEasterEggAsync(string? texto)
        => DoomEasterEggNavigator.TentarAbrirSeGatilhoAsync(texto, _vm, this, TxtBuscaGrade, RestaurarFiltroAnterior);

    private void RestaurarFiltroAnterior()
    {
        _restaurandoBusca = true;
        try
        {
            var anterior = _vm?.TextoBuscaGrade ?? string.Empty;
            TxtBuscaGrade.Text = anterior;
            BtnLimparBuscaGrade.IsVisible = !string.IsNullOrEmpty(anterior);
        }
        finally { _restaurandoBusca = false; }
    }

    private void OnLimparBuscaGradeClick(object? sender, RoutedEventArgs e) => LimparBusca();

    private void OnLimparFiltrosGradeClick(object? sender, RoutedEventArgs e)
    {
        LimparBusca();
        if (_vm is not null)
        {
            ChkOcultarWatchlist.IsChecked = false;
            _vm.OcultarNaWatchlist = false;
            _vm.DiaSelecionado = SeasonGridState.DiaTodosIndex;
        }
    }

    private void OnOcultarWatchlistChanged(object? sender, RoutedEventArgs e)
    {
        if (_vm is not null) { _vm.OcultarNaWatchlist = ChkOcultarWatchlist.IsChecked == true; }
    }

    private void OnTemporadaComboChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_atualizando || _vm is null) { return; }
        DispararSelecaoTemporada(forcarRede: false);
    }

    private void OnAtualizarTemporadaClick(object? sender, RoutedEventArgs e)
        => DispararSelecaoTemporada(forcarRede: true);

    private void DispararSelecaoTemporada(bool forcarRede)
    {
        if (_vm is null) { return; }
        var idxEst = Math.Clamp(ComboTrimestre.SelectedIndex, 0, ProfileOptions.EstacoesTrimestrePt.Count - 1);
        var est = ProfileOptions.EstacoesTrimestrePt[idxEst].Chave;
        var ano = ComboAno.SelectedItem is int a ? a : _vm.Grade.AnoSelecionado;
        _ = _vm.SelecionarTemporadaAsync(est, ano, forcarRede);
    }

    private void OnCarregarMaisClick(object? sender, RoutedEventArgs e)
    {
        if (_vm is null) { return; }
        _vm.Grade.CarregarMais();
        if (_vm.Controller.ObterConfiguracaoAtual().AutoTranslateSynopses)
        {
            _ = _vm.TraduzirSinopsesVisiveisEmSegundoPlanoAsync();
        }
    }

    private void OnSinopseClick(object? sender, RoutedEventArgs e)
    {
        if (_vm is not null && sender is Button { DataContext: AnimeSeasonCardDto card })
        {
            _ = _vm.ExpandirOuTraduzirSinopseAsync(card.AnilistId);
        }
    }

    private void OnAcompanharClick(object? sender, RoutedEventArgs e) => UiAsyncGuard.FireAndForget(async () =>
    {
        if (_vm is null || sender is not Button { DataContext: AnimeSeasonCardDto card }) { return; }
        var owner = TopLevel.GetTopLevel(this) as Window;
        var modal = new ModalConfigurarAcompanhamento(_vm, card, owner);
        if (owner is not null) { await modal.ShowDialog(owner).ConfigureAwait(true); } else { modal.Show(); }
    }, msg => { if (_vm is not null) { _vm.Rodape.MensagemStatus = $"Falha ao abrir acompanhamento: {msg}"; } });

    private void OnEditarPerfilCardClick(object? sender, RoutedEventArgs e) => UiAsyncGuard.FireAndForget(async () =>
    {
        if (_vm is null || sender is not Button { DataContext: AnimeSeasonCardDto card }) { return; }
        var tracked = _vm.Controller.ListarWatchlistSnapshot().FirstOrDefault(w => w.AnilistId == card.AnilistId)
            ?? new TrackedAnimeDto(card.AnilistId, card.Title, new SearchProfile(), card.CoverLocalPath, [], 0, card.TotalEpisodes ?? 0, "Padrão", card.CoverUrl);
        var owner = TopLevel.GetTopLevel(this) as Window;
        var modal = new ModalPerfilAnime(_vm, tracked, owner);
        if (owner is not null) { await modal.ShowDialog(owner).ConfigureAwait(true); } else { modal.Show(); }
    }, msg => { if (_vm is not null) { _vm.Rodape.MensagemStatus = $"Falha ao abrir perfil: {msg}"; } });
}
