using Ace.Desktop.Infra;
using Ace.Domain;
using Ace.Presentation;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace Ace.Desktop.Modals;

/// <summary>Provisionamento e verificação das ferramentas sidecar no Assistente Inicial.</summary>
public sealed partial class WizardConfiguracaoInicial
{
    private async Task ExecutarAcaoItemAsync(string chave)
    {
        if (_preparando) { return; }
        _preparando = true;
        BarProgresso.IsVisible = true;
        BarProgresso.IsIndeterminate = true;
        try
        {
            switch (chave)
            {
                case "qb" or "qbittorrent":
                    if (_vm.Controller.ObterConfiguracaoAtual().QbModo == ModoQBittorrent.Avancado)
                    {
                        var diag = await _vm.Controller.TestarConexaoQbAsync().ConfigureAwait(true);
                        var visual = QBittorrentPresenter.ApresentarDiagnostico(diag);
                        TxtStatusWizard.Text = diag.Ok
                            ? $"{visual.TituloCurto}: {visual.DetalheAmigavel}"
                            : $"{visual.TituloCurto}: {visual.DetalheAmigavel} Ative a Interface Web no seu qBittorrent (Ferramentas -> Opções -> Interface Web).";
                    }
                    else
                    {
                        var (_, qbMsg) = await _vm.Controller.IniciarQbGerenciadoAsync().ConfigureAwait(true);
                        TxtStatusWizard.Text = qbMsg;
                    }
                    break;
                case "tradutor":
                    TxtStatusWizard.Text = "Baixando TradutorLegendas portátil...";
                    await _vm.Controller.BaixarTradutorPortatilAsync(PostarProgresso).ConfigureAwait(true);
                    break;
                case "mpchc":
                    TxtStatusWizard.Text = "Baixando MPC-HC portátil...";
                    await _vm.Controller.BaixarMpchcPortatilAsync(PostarProgresso).ConfigureAwait(true);
                    break;
                case "mkvtoolnix":
                    TxtStatusWizard.Text = "Instalando MKVToolNix via Winget...";
                    var ok = await _vm.Controller.InstalarViaWingetAsync("mkvtoolnix").ConfigureAwait(true);
                    TxtStatusWizard.Text = ok ? "MKVToolNix instalado." : "Falha ao instalar MKVToolNix via Winget.";
                    break;
            }
            AtualizarChecklist();
        }
        catch (Exception ex) { TxtStatusWizard.Text = $"Falha ao preparar {chave}: {ex.Message}"; }
        finally
        {
            _preparando = false;
            BarProgresso.IsIndeterminate = false;
            BarProgresso.IsVisible = false;
        }
    }

    private void OnPrepararTudoClick(object? sender, RoutedEventArgs e) => UiAsyncGuard.FireAndForget(async () =>
    {
        if (_preparando) { return; }
        _preparando = true;
        BtnPrepararTudo.IsEnabled = false;
        BarProgresso.IsVisible = true;
        BarProgresso.IsIndeterminate = false;
        try
        {
            var (_, msg) = await _vm.Controller.PrepararTudoAutomaticamenteAsync(PostarProgresso).ConfigureAwait(true);
            TxtStatusWizard.Text = msg;
            AtualizarChecklist();
        }
        finally
        {
            _preparando = false;
            BtnPrepararTudo.IsEnabled = true;
            BarProgresso.IsVisible = false;
        }
    }, msg => TxtStatusWizard.Text = $"Falha ao preparar ferramentas: {msg}");

    private void PostarProgresso(double progresso, string texto) =>
        Dispatcher.UIThread.Post(() =>
        {
            BarProgresso.IsIndeterminate = progresso <= 0;
            BarProgresso.Value = Math.Clamp(progresso * 100.0, 0, 100);
            TxtStatusWizard.Text = texto;
        });

    private void OnReverificarClick(object? sender, RoutedEventArgs e)
    {
        AtualizarChecklist();
        TxtStatusWizard.Text = "Checklist 4/4 reavaliado.";
    }

    private void OnAbrirConfigClick(object? sender, RoutedEventArgs e) => UiAsyncGuard.FireAndForget(async () =>
    {
        var modal = new ModalConfiguracoes(_vm, this, abaInicial: 2);
        await modal.ShowDialog(this).ConfigureAwait(true);
        AtualizarChecklist();
    }, msg => TxtStatusWizard.Text = $"Falha ao abrir configurações: {msg}");
}
