using Ace.Desktop.Infra;
using Ace.Presentation.ViewModels;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;

namespace Ace.Desktop.Modals.ConfigTabs;

/// <summary>Aba Armazenamento do Modal de Configurações (diagnóstico, limpeza seletiva e migração).</summary>
public sealed partial class AbaConfigArmazenamentoView : UserControl
{
    private ConfiguracoesViewModel? _vm;

    public AbaConfigArmazenamentoView()
    {
        InitializeComponent();
    }

    public void Vincular(ConfiguracoesViewModel vm)
    {
        _vm = vm ?? throw new ArgumentNullException(nameof(vm));
        TxtNovaPastaBib.Text = vm.Draft.LibraryDir;
        TxtPastaTemp.Text = vm.Draft.TempDownloadsDir;
        Sincronizar();
        _ = AtualizarAsync();
    }

    public void AplicarNoDraft()
    {
        if (_vm is null) { return; }
        _vm.AtualizarDraft(cfg => cfg with
        {
            LibraryDir = (TxtNovaPastaBib.Text ?? string.Empty).Trim(),
            TempDownloadsDir = (TxtPastaTemp.Text ?? string.Empty).Trim()
        });
    }

    private void Sincronizar()
    {
        if (_vm is null) { return; }
        var st = _vm.Armazenamento;
        TxtBibBytes.Text = st.EspacoBibliotecaTexto;
        TxtDlBytes.Text = st.EspacoDownloadsTexto;
        TxtHardlinksBytes.Text = st.HardlinksTexto;
        TxtLivreBytes.Text = st.EspacoLivreTexto;
        TxtSobrasResumo.Text = $"Sobras: {st.SobrasTexto}";
        ChkLimparTemp.Content = $"Incluir sobras temporárias e assistidos antigos ({st.SobrasTempTexto})";
        ChkLimparOrfaosBib.Content = $"Incluir arquivos órfãos da Biblioteca ({st.OrfaosBibliotecaTexto})";
        BtnMigrarTempLegado.IsVisible = st.PossuiTempLegado;
        TxtStatusArmazenamento.Text = st.StatusMensagem;
    }

    private async Task AtualizarAsync()
    {
        if (_vm is null) { return; }
        await _vm.Armazenamento.AtualizarDiagnosticoAsync().ConfigureAwait(true);
        Sincronizar();
    }

    private void OnAtualizarDiagnosticoClick(object? sender, RoutedEventArgs e) => ExecutarAcao(AtualizarAsync);
    private void OnAbrirBibliotecaClick(object? sender, RoutedEventArgs e) => _vm?.Armazenamento.AbrirPastaBiblioteca();
    private void OnOtimizarHardlinksClick(object? sender, RoutedEventArgs e) => ExecutarAcao(async () =>
    {
        if (_vm is null) { return; }
        await _vm.Armazenamento.OtimizarHardlinksAsync().ConfigureAwait(true);
        Sincronizar();
    });

    private void OnSolicitarLimparSobrasClick(object? sender, RoutedEventArgs e)
    {
        if (_vm is null) { return; }
        var incTemp = ChkLimparTemp.IsChecked == true;
        var incBib = ChkLimparOrfaosBib.IsChecked == true;
        if (!incTemp && !incBib)
        {
            TxtStatusArmazenamento.Text = "Selecione ao menos uma categoria de limpeza antes de continuar.";
            return;
        }
        ConfirmacaoBar.Solicitar(
            "Remover arquivos selecionados e torrents órfãos? Episódios ativos e em seeding permanecem protegidos.",
            async () =>
            {
                await _vm.Armazenamento.LimparSobrasAsync(incTemp, incBib, removerTorrentsOrfaos: true).ConfigureAwait(true);
                Sincronizar();
            });
    }

    private void OnMigrarTempLegadoClick(object? sender, RoutedEventArgs e) => ExecutarAcao(async () =>
    {
        if (_vm is null) { return; }
        await _vm.Armazenamento.MigrarTempLegadoAsync().ConfigureAwait(true);
        Sincronizar();
    });

    private void OnAvaliarMigracaoClick(object? sender, RoutedEventArgs e)
    {
        if (_vm is null) { return; }
        _vm.Armazenamento.AvaliarMigracao(TxtNovaPastaBib.Text);
        Sincronizar();
    }

    private void OnSolicitarMigracaoClick(object? sender, RoutedEventArgs e) => ExecutarAcao(async () =>
    {
        if (_vm is null) { return; }
        var destino = (TxtNovaPastaBib.Text ?? string.Empty).Trim();
        var owner = TopLevel.GetTopLevel(this) as Window;
        var modal = new ModalAvisoMigracao(_vm, _vm.Draft.LibraryDir, destino, owner);
        var ok = owner is not null && await modal.ShowDialog<bool>(owner).ConfigureAwait(true);
        if (ok && (modal.MigrouComSucesso || modal.ApenasAlterouCaminho))
        {
            _vm.AtualizarDraft(c => c with { LibraryDir = destino });
            TxtNovaPastaBib.Text = _vm.Draft.LibraryDir;
            TxtPastaTemp.Text = _vm.Draft.TempDownloadsDir;
            Sincronizar();
        }
    });

    private void OnEscolherBibliotecaClick(object? sender, RoutedEventArgs e) => ExecutarAcao(async () =>
    {
        var pasta = await SelecionarPastaAsync("Selecionar pasta da Biblioteca").ConfigureAwait(true);
        if (!string.IsNullOrWhiteSpace(pasta)) { TxtNovaPastaBib.Text = pasta; }
    });

    private void OnEscolherTempClick(object? sender, RoutedEventArgs e) => ExecutarAcao(async () =>
    {
        var pasta = await SelecionarPastaAsync("Selecionar pasta de downloads temporários").ConfigureAwait(true);
        if (!string.IsNullOrWhiteSpace(pasta)) { TxtPastaTemp.Text = pasta; }
    });

    private async Task<string?> SelecionarPastaAsync(string titulo)
    {
        var top = TopLevel.GetTopLevel(this);
        if (top?.StorageProvider is null) { return null; }
        var pastas = await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = titulo, AllowMultiple = false }).ConfigureAwait(true);
        return pastas.Count > 0 ? pastas[0].TryGetLocalPath() : null;
    }

    private void ExecutarAcao(Func<Task> acao) => UiAsyncGuard.FireAndForget(acao, msg => TxtStatusArmazenamento.Text = $"Falha: {msg}");
}
