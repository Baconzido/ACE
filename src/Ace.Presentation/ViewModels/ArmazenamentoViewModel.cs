using Ace.Domain;
using Ace.Ports;

namespace Ace.Presentation.ViewModels;

/// <summary>ViewModel Zero-GUI para diagnóstico de disco, limpeza segura de sobras e migração da Biblioteca.</summary>
public sealed class ArmazenamentoViewModel : ViewModelBase
{
    private readonly IArmazenamentoControllerPort _controller;
    private readonly Action<Action> _dispatchUi;
    private DiagnosticoArmazenamentoDisco _diagnostico = new();
    private ResultadoMigracaoBiblioteca? _ultimaAvaliacao;
    private string _destinoMigracao = string.Empty;
    private string _statusMensagem = "Clique em Atualizar Diagnóstico para medir o uso real de disco.";
    private bool _ocupado;

    public ArmazenamentoViewModel(IArmazenamentoControllerPort controller, IInterfaceGraficaPort? gui = null)
    {
        _controller = controller ?? throw new ArgumentNullException(nameof(controller));
        _dispatchUi = gui is not null ? gui.Dispatch : static acao => acao();
    }

    public DiagnosticoArmazenamentoDisco Diagnostico
    {
        get => _diagnostico;
        private set
        {
            if (SetField(ref _diagnostico, value))
            {
                RaisePropertyChanged(nameof(EspacoBibliotecaTexto));
                RaisePropertyChanged(nameof(EspacoDownloadsTexto));
                RaisePropertyChanged(nameof(EspacoLivreTexto));
                RaisePropertyChanged(nameof(SobrasTexto));
                RaisePropertyChanged(nameof(SobrasTempTexto));
                RaisePropertyChanged(nameof(OrfaosBibliotecaTexto));
                RaisePropertyChanged(nameof(PossuiTempLegado));
                RaisePropertyChanged(nameof(HardlinksTexto));
            }
        }
    }

    public ResultadoMigracaoBiblioteca? UltimaAvaliacao { get => _ultimaAvaliacao; private set => SetField(ref _ultimaAvaliacao, value); }
    public string DestinoMigracao { get => _destinoMigracao; set => SetField(ref _destinoMigracao, value); }
    public string StatusMensagem { get => _statusMensagem; set => SetField(ref _statusMensagem, value); }
    public bool Ocupado { get => _ocupado; private set => SetField(ref _ocupado, value); }

    public string EspacoBibliotecaTexto => $"Biblioteca: {Formatadores.FormatarTamanhoBytes(Diagnostico.BytesBiblioteca)}";
    public string EspacoDownloadsTexto => $"Downloads temporários: {Formatadores.FormatarTamanhoBytes(Diagnostico.BytesDownloads)}";
    public string EspacoLivreTexto => $"Livre no volume: {Formatadores.FormatarTamanhoBytes(Diagnostico.BytesLivresVolume)}";
    public string HardlinksTexto => $"Compartilhado por hardlink: {Formatadores.FormatarTamanhoBytes(Diagnostico.BytesHardlinksCompartilhados)}";
    public string SobrasTempTexto => (Diagnostico.QuantidadeOrfaosTemp + Diagnostico.QuantidadeSobrasTempAssistidos) > 0
        ? $"{Diagnostico.QuantidadeOrfaosTemp + Diagnostico.QuantidadeSobrasTempAssistidos} item(ns) ({Formatadores.FormatarTamanhoBytes(Diagnostico.BytesOrfaosTemp + Diagnostico.BytesSobrasTempAssistidos)})"
        : "0 B";
    public string OrfaosBibliotecaTexto => Diagnostico.QuantidadeOrfaosBiblioteca > 0
        ? $"{Diagnostico.QuantidadeOrfaosBiblioteca} arquivo(s) ({Formatadores.FormatarTamanhoBytes(Diagnostico.BytesOrfaosBiblioteca)})"
        : "0 B";
    public bool PossuiTempLegado => Diagnostico.PossuiTempLegado;
    public string SobrasTexto => Diagnostico.QtdSobras > 0 || Diagnostico.QtdTorrentsOrfaos > 0
        ? $"{Diagnostico.QtdSobras} arquivo(s) ({Formatadores.FormatarTamanhoBytes(Diagnostico.BytesSobras)}) e {Diagnostico.QtdTorrentsOrfaos} torrent(s) órfão(s)"
        : "Nenhuma sobra órfã detectada.";

    public async Task AtualizarDiagnosticoAsync(CancellationToken ct = default)
    {
        NaUi(() => Ocupado = true);
        try
        {
            var diag = await _controller.InspecionarArmazenamentoAsync(ct).ConfigureAwait(false);
            NaUi(() => { Diagnostico = diag; StatusMensagem = $"Diagnóstico atualizado ({SobrasTexto})."; });
        }
        finally { NaUi(() => Ocupado = false); }
    }

    public ResultadoMigracaoBiblioteca AvaliarMigracao(string? destino = null)
    {
        var alvo = string.IsNullOrWhiteSpace(destino) ? DestinoMigracao : destino.Trim();
        var res = _controller.AvaliarMigracaoBiblioteca(alvo);
        NaUi(() =>
        {
            DestinoMigracao = alvo;
            UltimaAvaliacao = res;
            StatusMensagem = res.Message;
        });
        return res;
    }

    public async Task<ResultadoMigracaoBiblioteca> ExecutarMigracaoAsync(CancellationToken ct = default)
    {
        var destino = DestinoMigracao;
        NaUi(() => Ocupado = true);
        try
        {
            var res = await _controller.MigrarBibliotecaAsync(destino, ct).ConfigureAwait(false);
            var diag = await _controller.InspecionarArmazenamentoAsync(ct).ConfigureAwait(false);
            NaUi(() => { UltimaAvaliacao = res; StatusMensagem = res.Message; Diagnostico = diag; });
            return res;
        }
        finally { NaUi(() => Ocupado = false); }
    }

    public Task<ResultadoLimpezaSobrasDisco> LimparSobrasAsync(bool removerTorrentsOrfaos = true, CancellationToken ct = default)
        => LimparSobrasAsync(true, false, removerTorrentsOrfaos, ct);

    public async Task<ResultadoLimpezaSobrasDisco> LimparSobrasAsync(
        bool incluirSobrasTemp,
        bool incluirOrfaosBiblioteca,
        bool removerTorrentsOrfaos = true,
        CancellationToken ct = default)
    {
        NaUi(() => Ocupado = true);
        try
        {
            var res = await _controller.LimparSobrasDiscoAsync(incluirSobrasTemp, incluirOrfaosBiblioteca, removerTorrentsOrfaos, ct).ConfigureAwait(false);
            var msg = string.IsNullOrWhiteSpace(res.Mensagem)
                ? $"Limpeza concluída: {res.ArquivosRemovidos} arquivo(s), {res.TorrentsRemovidos} torrent(s), {Formatadores.FormatarTamanhoBytes(res.BytesLiberados)} liberado(s)."
                : res.Mensagem;
            var diag = await _controller.InspecionarArmazenamentoAsync(ct).ConfigureAwait(false);
            NaUi(() => { StatusMensagem = msg; Diagnostico = diag; });
            return res;
        }
        finally { NaUi(() => Ocupado = false); }
    }

    public async Task<ResultadoMigracaoBiblioteca> MigrarTempLegadoAsync(CancellationToken ct = default)
    {
        NaUi(() => Ocupado = true);
        try
        {
            var res = await _controller.MigrarTempDownloadsLegadoAsync(ct).ConfigureAwait(false);
            var diag = await _controller.InspecionarArmazenamentoAsync(ct).ConfigureAwait(false);
            NaUi(() => { StatusMensagem = res.Message; Diagnostico = diag; });
            return res;
        }
        finally { NaUi(() => Ocupado = false); }
    }

    public async Task<ResultadoOtimizacaoBiblioteca> OtimizarHardlinksAsync(CancellationToken ct = default)
    {
        NaUi(() => Ocupado = true);
        try
        {
            var res = await _controller.OtimizarHardlinksAsync(ct).ConfigureAwait(false);
            var msg = string.IsNullOrWhiteSpace(res.Mensagem) ? $"Hardlinks otimizados: {res.HardlinksCriados} criado(s)." : res.Mensagem;
            var diag = await _controller.InspecionarArmazenamentoAsync(ct).ConfigureAwait(false);
            NaUi(() => { StatusMensagem = msg; Diagnostico = diag; });
            return res;
        }
        finally { NaUi(() => Ocupado = false); }
    }

    public bool AbrirPastaBiblioteca() => _controller.AbrirPastaBiblioteca(null);

    private void NaUi(Action acao) => _dispatchUi(acao);
}
