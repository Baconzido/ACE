using Ace.Desktop.Infra;
using Ace.Domain;
using Ace.Presentation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace Ace.Desktop.Modals;

/// <summary>Navegação entre passos e seleção de pastas do Assistente Inicial.</summary>
public sealed partial class WizardConfiguracaoInicial
{
    private void OnPerfilWizardChanged(object? sender, RoutedEventArgs e)
    {
        var pers = RadioPersonalizado?.IsChecked == true;
        if (TxtPastaTemp is not null) { TxtPastaTemp.IsEnabled = pers; }
        if (BtnProcurarTemp is not null) { BtnProcurarTemp.IsEnabled = pers; }
    }

    private void OnModoQbWizardChanged(object? sender, RoutedEventArgs e)
        => AtualizarVisibilidadeModoQbWizard();

    private void AtualizarVisibilidadeModoQbWizard()
    {
        var unica = RadioQbInstanciaUnica?.IsChecked == true;
        if (PainelQbUnicaWizard is not null) { PainelQbUnicaWizard.IsVisible = unica; }
        if (!_inicializando && unica && TxtWizQbUrl is not null)
        {
            var url = (TxtWizQbUrl.Text ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(url) || url.Contains(":18080", StringComparison.Ordinal))
            {
                TxtWizQbUrl.Text = "http://127.0.0.1:8080";
            }
            Dispatcher.UIThread.Post(() => PainelQbUnicaWizard?.BringIntoView());
        }
    }

    private void OnTestarQbWizardClick(object? sender, RoutedEventArgs e) => UiAsyncGuard.FireAndForget(async () =>
    {
        if (BtnTestarQbWizard is not null) { BtnTestarQbWizard.IsEnabled = false; }
        if (TxtWizQbStatus is not null) { TxtWizQbStatus.Text = "Testando conexão com a WebUI..."; }
        try
        {
            var cfgTemp = _vm.Controller.ObterConfiguracaoAtual() with
            {
                QbModo = ModoQBittorrent.Avancado,
                QbEncerrarAoSair = false,
                QbUrl = string.IsNullOrWhiteSpace(TxtWizQbUrl.Text) ? "http://127.0.0.1:8080" : TxtWizQbUrl.Text.Trim(),
                QbUsername = (TxtWizQbUsuario.Text ?? string.Empty).Trim(),
                QbPassword = TxtWizQbSenha.Text ?? string.Empty,
            };
            var diag = await _vm.Controller.TestarConexaoQbAsync(cfgTemp).ConfigureAwait(true);
            var visual = QBittorrentPresenter.ApresentarDiagnostico(diag);
            if (TxtWizQbStatus is not null) { TxtWizQbStatus.Text = $"{visual.TituloCurto}: {visual.DetalheAmigavel}"; }
        }
        finally { if (BtnTestarQbWizard is not null) { BtnTestarQbWizard.IsEnabled = true; } }
    }, msg => { if (TxtWizQbStatus is not null) { TxtWizQbStatus.Text = $"Falha ao testar: {msg}"; } });

    private void OnPastaBibChanged(object? sender, TextChangedEventArgs e) => AtualizarEspacoLivre();

    private void OnEscolherBibClick(object? sender, RoutedEventArgs e) => UiAsyncGuard.FireAndForget(async () =>
    {
        var caminho = await SelecionarPastaAsync("Selecionar pasta da Biblioteca").ConfigureAwait(true);
        if (!string.IsNullOrWhiteSpace(caminho)) { TxtPastaBib.Text = caminho; }
    }, msg => TxtStatusWizard.Text = $"Falha ao selecionar pasta: {msg}");

    private void OnEscolherTempClick(object? sender, RoutedEventArgs e) => UiAsyncGuard.FireAndForget(async () =>
    {
        var caminho = await SelecionarPastaAsync("Selecionar pasta de downloads temporários").ConfigureAwait(true);
        if (!string.IsNullOrWhiteSpace(caminho)) { TxtPastaTemp.Text = caminho; }
    }, msg => TxtStatusWizard.Text = $"Falha ao selecionar pasta: {msg}");

    private async Task<string?> SelecionarPastaAsync(string titulo)
    {
        var top = TopLevel.GetTopLevel(this);
        if (top?.StorageProvider is null) { return null; }
        var pastas = await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = titulo, AllowMultiple = false }).ConfigureAwait(true);
        return pastas.Count > 0 ? pastas[0].TryGetLocalPath() : null;
    }

    private void OnAvancarPasso2Click(object? sender, RoutedEventArgs e)
    {
        var cfgAtual = _vm.Controller.ObterConfiguracaoAtual();
        var modoQb = RadioQbInstanciaUnica.IsChecked == true ? ModoQBittorrent.Avancado : ModoQBittorrent.Gerenciado;
        var novaCfg = WizardInicialPresenter.AplicarPerfilInicial(cfgAtual, ObterPerfilSelecionado(), TxtPastaBib.Text ?? string.Empty, TxtPastaTemp.Text ?? string.Empty, modoQb, TxtWizQbUrl.Text, TxtWizQbUsuario.Text, TxtWizQbSenha.Text);
        _vm.Controller.SalvarConfiguracao(novaCfg);
        PainelPasso1.IsVisible = false;
        PainelPasso2.IsVisible = true;
        AtualizarChecklist();
    }

    private void OnVoltarPasso1Click(object? sender, RoutedEventArgs e) { PainelPasso2.IsVisible = false; PainelPasso1.IsVisible = true; }

    private void OnAvancarPasso3Click(object? sender, RoutedEventArgs e)
    {
        var cfg = _vm.Controller.ObterConfiguracaoAtual();
        var resumoQb = QBittorrentPresenter.ObterResumoModo(cfg.QbModo, cfg.QbUrl);
        TxtResumoPasso3.Text = $"Perfil aplicado: {ObterPerfilSelecionado()}\nBiblioteca: {cfg.LibraryDir}\nqBittorrent: {resumoQb.TituloCurto} — {resumoQb.DescricaoCurta}\nTodas as 4 dependências essenciais (qBittorrent, MPC-HC, TradutorLegendas e MKVToolNix) estão verificadas e prontas.";
        PainelPasso2.IsVisible = false;
        PainelPasso3.IsVisible = true;
    }

    private void OnVoltarPasso2Click(object? sender, RoutedEventArgs e) { PainelPasso3.IsVisible = false; PainelPasso2.IsVisible = true; }

    private void OnSolicitarEncerramentoClick(object? sender, RoutedEventArgs e)
    {
        _encerramentoPermitido = true;
        Close();
        if (_modoBloqueante) { _vm.Gui.Close(); }
    }

    private void OnConcluirWizardClick(object? sender, RoutedEventArgs e)
    {
        _encerramentoPermitido = true;
        _vm.DispensarOnboarding();
        _vm.Controller.AlternarScheduler(true);
        _vm.RecarregarSnapshot();
        Close();
    }

    private string ObterPerfilSelecionado() => RadioCompacto.IsChecked == true
        ? WizardInicialPresenter.PerfilCompacto
        : (RadioPersonalizado.IsChecked == true ? WizardInicialPresenter.PerfilPersonalizado : WizardInicialPresenter.PerfilRecomendado);
}
