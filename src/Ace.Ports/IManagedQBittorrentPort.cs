using System.Text;

namespace Ace.Ports;

/// <summary>Resultado imutável da preparação de perfil isolado e credenciais da WebUI.</summary>
public sealed record ResultadoPreparacaoQB(
    string Url,
    string Usuario,
    string Senha,
    int Porta,
    string IniPath,
    bool AlterouCredenciais = false)
{
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append($"Url = {Url}, ");
        builder.Append($"Usuario = {Usuario}, ");
        builder.Append($"Senha = {(string.IsNullOrEmpty(Senha) ? string.Empty : "***")}, ");
        builder.Append($"Porta = {Porta}, ");
        builder.Append($"IniPath = {IniPath}, ");
        builder.Append($"AlterouCredenciais = {AlterouCredenciais}");
        return true;
    }
}

/// <summary>Contrato para gerenciar instância isolada do qBittorrent sem acoplar ao sistema operacional.</summary>
public interface IManagedQBittorrentPort
{
    string DetectarExecutavel(string caminhoCustomizado = "");

    ResultadoPreparacaoQB GarantirPerfilECredenciais(
        string profileDir,
        string urlAtual,
        string usuarioAtual,
        string senhaAtual);

    (bool Sucesso, string Mensagem) GarantirEmExecucao(
        string exePath,
        string profileDir,
        string url,
        Func<bool> testarOnline,
        bool forcar = false);

    Task<(bool Sucesso, string Mensagem)> GarantirEmExecucaoAsync(
        string exePath,
        string profileDir,
        string url,
        Func<CancellationToken, Task<bool>> testarOnlineAsync,
        bool forcar = false,
        CancellationToken ct = default) =>
        Task.FromResult(GarantirEmExecucao(
            exePath,
            profileDir,
            url,
            () => testarOnlineAsync(ct).GetAwaiter().GetResult(),
            forcar));

    bool EncerrarSeGerenciado(Func<bool> encerrarApiCallback);

    Task<bool> EncerrarSeGerenciadoAsync(
        Func<CancellationToken, Task<bool>> encerrarApiCallbackAsync,
        CancellationToken ct = default) =>
        Task.FromResult(EncerrarSeGerenciado(() => encerrarApiCallbackAsync(ct).GetAwaiter().GetResult()));
}
