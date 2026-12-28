using Ace.Domain;
using Ace.Ports;

namespace Ace.Presentation.ViewModels;

/// <summary>Ações assíncronas do ConfiguracoesViewModel com despacho estrito na UI thread.</summary>
public sealed partial class ConfiguracoesViewModel
{
    public Task<DiagnosticoConexaoDownloader> TestarConexaoQbAsync(CancellationToken ct = default)
        => TestarConexaoQbCoreAsync(null, ct);

    public Task<DiagnosticoConexaoDownloader> TestarConexaoQbAsync(
        ConfiguracaoSistema configTransitoria,
        CancellationToken ct = default)
        => TestarConexaoQbCoreAsync(configTransitoria, ct);

    private async Task<DiagnosticoConexaoDownloader> TestarConexaoQbCoreAsync(
        ConfiguracaoSistema? configTransitoria,
        CancellationToken ct)
    {
        NaUi(() => { Ocupado = true; StatusIntegracoes = "Testando conexão com qBittorrent WebUI..."; });
        try
        {
            var diag = configTransitoria is null
                ? await _configCtrl.TestarConexaoQbAsync(ct).ConfigureAwait(false)
                : await _configCtrl.TestarConexaoQbAsync(configTransitoria, ct).ConfigureAwait(false);
            NaUi(() => StatusIntegracoes = diag.Ok
                ? $"Conectado ({diag.VersaoApp ?? "qBittorrent"}) em {diag.UrlTestada}."
                : $"Falha: {diag.Mensagem}");
            return diag;
        }
        finally { NaUi(() => Ocupado = false); }
    }

    public async Task<(bool Iniciado, string Mensagem)> IniciarQbGerenciadoAsync(CancellationToken ct = default)
    {
        NaUi(() => { Ocupado = true; StatusIntegracoes = "Iniciando qBittorrent em perfil Zero-Config..."; });
        try
        {
            var res = await _configCtrl.IniciarQbGerenciadoAsync(ct).ConfigureAwait(false);
            NaUi(() => StatusIntegracoes = res.Mensagem);
            return res;
        }
        finally { NaUi(() => Ocupado = false); }
    }

    public async Task AtualizarTradutorAsync(CancellationToken ct = default)
    {
        NaUi(() => Ocupado = true);
        try
        {
            var caminho = await _ferramentasCtrl.AtualizarTradutorAsync(
                (p, m) => NaUi(() => { ProgressoAtualizacao = p * 100.0; StatusAtualizacao = m; }),
                ct).ConfigureAwait(false);
            var ferr = _ferramentasCtrl.DetectarFerramentas();
            NaUi(() => { Ferramentas = ferr; StatusAtualizacao = $"Tradutor atualizado em: {caminho}"; });
        }
        finally { NaUi(() => Ocupado = false); }
    }

    public async Task BaixarTradutorAsync(CancellationToken ct = default)
    {
        NaUi(() => Ocupado = true);
        try
        {
            var caminho = await _ferramentasCtrl.BaixarTradutorPortatilAsync(
                (p, m) => NaUi(() => { ProgressoAtualizacao = p * 100.0; StatusIntegracoes = m; }),
                ct).ConfigureAwait(false);
            var ferr = _ferramentasCtrl.DetectarFerramentas();
            NaUi(() => { Ferramentas = ferr; StatusIntegracoes = $"Tradutor pronto em: {caminho}"; });
        }
        finally { NaUi(() => Ocupado = false); }
    }

    public async Task BaixarMpchcAsync(CancellationToken ct = default)
    {
        NaUi(() => Ocupado = true);
        try
        {
            var caminho = await _ferramentasCtrl.BaixarMpchcPortatilAsync(
                (p, m) => NaUi(() => { ProgressoAtualizacao = p * 100.0; StatusIntegracoes = m; }),
                ct).ConfigureAwait(false);
            var ferr = _ferramentasCtrl.DetectarFerramentas();
            NaUi(() => { Ferramentas = ferr; StatusIntegracoes = $"MPC-HC pronto em: {caminho}"; });
        }
        finally { NaUi(() => Ocupado = false); }
    }

    public async Task<bool> InstalarViaWingetAsync(string ferramenta, CancellationToken ct = default)
    {
        NaUi(() => { Ocupado = true; StatusIntegracoes = $"Instalando {ferramenta} via Winget..."; });
        try
        {
            var ok = await _ferramentasCtrl.InstalarViaWingetAsync(ferramenta, ct).ConfigureAwait(false);
            var ferr = _ferramentasCtrl.DetectarFerramentas();
            NaUi(() =>
            {
                Ferramentas = ferr;
                StatusIntegracoes = ok ? $"{ferramenta} instalado via Winget." : $"Não foi possível instalar {ferramenta} via Winget.";
            });
            return ok;
        }
        finally { NaUi(() => Ocupado = false); }
    }

    public async Task VerificarAtualizacoesAsync(CancellationToken ct = default)
    {
        NaUi(() => { Ocupado = true; StatusAtualizacao = "Consultando releases no GitHub..."; });
        try
        {
            var verAce = await _ferramentasCtrl.VerificarAtualizacaoAceAsync(ct).ConfigureAwait(false);
            var verTdl = await _ferramentasCtrl.VerificarAtualizacaoTradutorAsync(ct).ConfigureAwait(false);
            NaUi(() =>
            {
                VerificacaoAce = verAce;
                VerificacaoTradutor = verTdl;
                StatusAtualizacao = verAce.Disponivel
                    ? $"Nova versão disponível: v{verAce.VersaoDisponivel} (atual: v{verAce.VersaoAtual})."
                    : (!string.IsNullOrWhiteSpace(verAce.Erro)
                        ? $"Verificação: {verAce.Erro}"
                        : $"ACE já está na versão mais recente (v{verAce.VersaoAtual}).");
            });
        }
        finally { NaUi(() => Ocupado = false); }
    }

    public async Task<PlanoAplicacaoAtualizacao?> PrepararAtualizacaoAceAsync(CancellationToken ct = default)
    {
        var verificacao = VerificacaoAce;
        if (verificacao is null || !verificacao.Disponivel) { return null; }
        NaUi(() => Ocupado = true);
        try
        {
            var plano = await _ferramentasCtrl.PrepararAtualizacaoAceAsync(
                verificacao,
                (p, m) => NaUi(() => { ProgressoAtualizacao = p * 100.0; StatusAtualizacao = m; }),
                ct).ConfigureAwait(false);
            NaUi(() => { PlanoAce = plano; StatusAtualizacao = $"Pacote v{plano.VersaoDestino} validado por SHA-256 e pronto para aplicar."; });
            return plano;
        }
        finally { NaUi(() => Ocupado = false); }
    }
}
