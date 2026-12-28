using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using Ace.Ports;

namespace Ace.Adapters.System;

/// <summary>Desfecho da sonda de login na WebUI que ocupa a porta do perfil gerenciado.</summary>
public enum ResultadoSondaWebUi
{
    /// <summary>A WebUI aceitou as credenciais do perfil.</summary>
    Confirmada,

    /// <summary>Quem está na porta respondeu e não é a instância gerenciada, ou recusou a conexão.</summary>
    Recusada,

    /// <summary>A conexão foi aceita, mas não houve resposta dentro do tempo limite.</summary>
    SemResposta,
}

/// <summary>Provisiona perfil isolado, garante instância única e encerra qBittorrent gerenciado.</summary>
public sealed class QBittorrentProcessManager : IManagedQBittorrentPort, IDisposable
{
    public const int PortaWebUiPadrao = 18080;
    public const int PortaWebUiMax = 18099;

    private readonly DetectorFerramentas _detector;
    private readonly Func<IReadOnlyList<string>, Process?> _processStarter;
    private readonly Func<int, bool> _verificadorPorta;
    private readonly Func<int, string, string, ResultadoSondaWebUi> _verificadorInstanciaGerenciada;
    private readonly Func<DateTimeOffset> _relogio;
    private readonly Action<TimeSpan> _sleeper;
    private readonly TimeSpan _timeoutInicio;
    private readonly TimeSpan _cooldownFalha;
    private readonly SemaphoreSlim _opLock = new(1, 1);
    private Process? _processo;
    private bool _iniciadoPeloAce;
    private DateTimeOffset? _ultimaFalhaTs;
    private bool _disposed;

    public QBittorrentProcessManager(
        DetectorFerramentas detector,
        Func<IReadOnlyList<string>, Process?>? processStarter = null,
        Func<int, bool>? verificadorPorta = null,
        Func<DateTimeOffset>? relogio = null,
        Action<TimeSpan>? sleeper = null,
        TimeSpan? timeoutInicio = null,
        TimeSpan? cooldownFalha = null,
        Func<int, string, string, ResultadoSondaWebUi>? verificadorInstanciaGerenciada = null)
    {
        _detector = detector ?? throw new ArgumentNullException(nameof(detector));
        _processStarter = processStarter ?? LancarProcessoMinimizado;
        _verificadorPorta = verificadorPorta ?? PortaLoopbackLivre;
        _verificadorInstanciaGerenciada = verificadorInstanciaGerenciada ?? SondaWebUiGerenciadaAtiva;
        _relogio = relogio ?? (() => DateTimeOffset.UtcNow);
        _sleeper = sleeper ?? Thread.Sleep;
        _timeoutInicio = timeoutInicio is { TotalSeconds: >= 1 } ? timeoutInicio.Value : TimeSpan.FromSeconds(10);
        _cooldownFalha = cooldownFalha ?? TimeSpan.FromSeconds(45);
    }

    public string DetectarExecutavel(string caminhoCustomizado = "")
    {
        var cand = (caminhoCustomizado ?? string.Empty).Trim();
        if (!string.IsNullOrEmpty(cand) && File.Exists(cand))
        {
            return Path.GetFullPath(cand);
        }
        var det = _detector.DetectarQBittorrent();
        return det.Encontrado ? det.Caminho : string.Empty;
    }

    public int ResolverPortaWebUiDisponivel(int portaPreferida = PortaWebUiPadrao)
    {
        var candidatos = new List<int> { portaPreferida };
        for (var p = PortaWebUiPadrao; p <= PortaWebUiMax; p++)
        {
            if (p != portaPreferida)
            {
                candidatos.Add(p);
            }
        }
        foreach (var porta in candidatos)
        {
            if (porta is >= 1024 and <= 65535 && _verificadorPorta(porta))
            {
                return porta;
            }
        }
        return portaPreferida;
    }

    public ResultadoPreparacaoQB GarantirPerfilECredenciais(
        string profileDir,
        string urlAtual,
        string usuarioAtual,
        string senhaAtual)
    {
        _opLock.Wait();
        try
        {
            var caminhoIni = QBittorrentIniManager.ObterCaminhoIniPerfil(profileDir);
            var iniExiste = File.Exists(caminhoIni);
            var linhasIni = QBittorrentIniManager.LerLinhasIniQt(caminhoIni);

            var usuario = string.IsNullOrWhiteSpace(usuarioAtual) ? "ace" : usuarioAtual.Trim();
            var senha = senhaAtual ?? string.Empty;

            var portaIniRaw = QBittorrentIniManager.LerValorChaveIni(linhasIni, "Preferences", @"WebUI\Port");
            var portaBase = ExtrairPortaUrl(urlAtual, PortaWebUiPadrao);
            if (int.TryParse(portaIniRaw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var portaIni))
            {
                portaBase = portaIni;
            }
            if ((urlAtual ?? string.Empty).Trim() == "http://127.0.0.1:8080" && !iniExiste)
            {
                portaBase = PortaWebUiPadrao;
            }

            var processoVivo = _iniciadoPeloAce && _processo is { HasExited: false };
            var instanciaPerfilAtiva = processoVivo
                || (iniExiste
                    && !string.IsNullOrEmpty(senha)
                    && senha != "adminadmin"
                    && !_verificadorPorta(portaBase)
                    // Sem resposta não prova que a porta é de outro serviço: trocar porta e INI
                    // desconectaria um qBittorrent gerenciado que só está ocupado.
                    && _verificadorInstanciaGerenciada(portaBase, usuario, senha) != ResultadoSondaWebUi.Recusada);

            if (instanciaPerfilAtiva)
            {
                var urlPreservada = $"http://127.0.0.1:{portaBase}";
                var alterouCampos = !string.Equals(urlPreservada, (urlAtual ?? string.Empty).Trim(), StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(usuario, (usuarioAtual ?? string.Empty).Trim());
                return new ResultadoPreparacaoQB(urlPreservada, usuario, senha, portaBase, caminhoIni, alterouCampos);
            }

            var alterou = false;
            if (string.IsNullOrEmpty(senha) || senha == "adminadmin")
            {
                senha = QBittorrentPbkdf2.GerarSenhaWebUi();
                alterou = true;
            }

            var porta = ResolverPortaWebUiDisponivel(portaBase);
            var novaUrl = $"http://127.0.0.1:{porta}";
            if (novaUrl != (urlAtual ?? string.Empty).Trim() || usuario != (usuarioAtual ?? string.Empty).Trim())
            {
                alterou = true;
            }

            var hashAtual = QBittorrentIniManager.LerValorChaveIni(linhasIni, "Preferences", @"WebUI\Password_PBKDF2") ?? string.Empty;
            var hashFinal = QBittorrentPbkdf2.ValidarHashPbkdf2(senha, hashAtual)
                ? hashAtual.Trim().Trim('"', '\'')
                : QBittorrentPbkdf2.GerarHashPbkdf2(senha);

            var iniGravado = QBittorrentIniManager.GarantirConfiguracaoIni(profileDir, porta, usuario, hashFinal);
            return new ResultadoPreparacaoQB(novaUrl, usuario, senha, porta, iniGravado, alterou);
        }
        finally
        {
            _opLock.Release();
        }
    }

    public (bool Sucesso, string Mensagem) GarantirEmExecucao(
        string exePath,
        string profileDir,
        string url,
        Func<bool> testarOnline,
        bool forcar = false)
    {
        _opLock.Wait();
        try
        {
            if (testarOnline())
            {
                return (true, "qBittorrent conectado.");
            }

            var agora = _relogio();
            if (!forcar && _ultimaFalhaTs.HasValue && (agora - _ultimaFalhaTs.Value) < _cooldownFalha)
            {
                return (false, "Aguardando intervalo antes de tentar iniciar o qBittorrent novamente.");
            }

            var exe = DetectarExecutavel(exePath);
            if (string.IsNullOrEmpty(exe))
            {
                _ultimaFalhaTs = _relogio();
                return (false, "Executável do qBittorrent não encontrado.");
            }

            var perfilAbs = Path.GetFullPath(profileDir);
            Directory.CreateDirectory(perfilAbs);

            Process? proc;
            try
            {
                proc = _processStarter([exe, $"--profile={perfilAbs}", "--no-splash"]);
            }
            catch (Exception exc)
            {
                _ultimaFalhaTs = _relogio();
                return (false, $"Falha ao iniciar qBittorrent: {exc.Message}");
            }

            _processo?.Dispose();
            _processo = proc;
            _iniciadoPeloAce = true;

            var inicio = _relogio();
            var esperaMs = 250;
            while ((_relogio() - inicio) < _timeoutInicio)
            {
                if (testarOnline())
                {
                    _ultimaFalhaTs = null;
                    return (true, "qBittorrent iniciado e conectado.");
                }
                if (proc is not null && proc.HasExited)
                {
                    _ultimaFalhaTs = _relogio();
                    return (false, "qBittorrent encerrou antes de responder na WebUI.");
                }
                _sleeper(TimeSpan.FromMilliseconds(esperaMs));
                esperaMs = Math.Min(500, esperaMs + 50);
            }

            if (testarOnline())
            {
                _ultimaFalhaTs = null;
                return (true, "qBittorrent iniciado e conectado.");
            }

            _ultimaFalhaTs = _relogio();
            return (false, "qBittorrent iniciado, mas a WebUI não respondeu dentro do tempo limite.");
        }
        finally
        {
            _opLock.Release();
        }
    }

    public async Task<(bool Sucesso, string Mensagem)> GarantirEmExecucaoAsync(
        string exePath,
        string profileDir,
        string url,
        Func<CancellationToken, Task<bool>> testarOnlineAsync,
        bool forcar = false,
        CancellationToken ct = default)
    {
        await _opLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (await testarOnlineAsync(ct).ConfigureAwait(false))
            {
                return (true, "qBittorrent conectado.");
            }

            var agora = _relogio();
            if (!forcar && _ultimaFalhaTs.HasValue && (agora - _ultimaFalhaTs.Value) < _cooldownFalha)
            {
                return (false, "Aguardando intervalo antes de tentar iniciar o qBittorrent novamente.");
            }

            var exe = DetectarExecutavel(exePath);
            if (string.IsNullOrEmpty(exe))
            {
                _ultimaFalhaTs = _relogio();
                return (false, "Executável do qBittorrent não encontrado.");
            }

            var perfilAbs = Path.GetFullPath(profileDir);
            Directory.CreateDirectory(perfilAbs);

            Process? proc;
            try
            {
                proc = _processStarter([exe, $"--profile={perfilAbs}", "--no-splash"]);
            }
            catch (Exception exc)
            {
                _ultimaFalhaTs = _relogio();
                return (false, $"Falha ao iniciar qBittorrent: {exc.Message}");
            }

            _processo?.Dispose();
            _processo = proc;
            _iniciadoPeloAce = true;

            var inicio = _relogio();
            var esperaMs = 250;
            while ((_relogio() - inicio) < _timeoutInicio)
            {
                if (await testarOnlineAsync(ct).ConfigureAwait(false))
                {
                    _ultimaFalhaTs = null;
                    return (true, "qBittorrent iniciado e conectado.");
                }
                if (proc is not null && proc.HasExited)
                {
                    _ultimaFalhaTs = _relogio();
                    return (false, "qBittorrent encerrou antes de responder na WebUI.");
                }
                await Task.Delay(TimeSpan.FromMilliseconds(esperaMs), ct).ConfigureAwait(false);
                esperaMs = Math.Min(500, esperaMs + 50);
            }

            if (await testarOnlineAsync(ct).ConfigureAwait(false))
            {
                _ultimaFalhaTs = null;
                return (true, "qBittorrent iniciado e conectado.");
            }

            _ultimaFalhaTs = _relogio();
            return (false, "qBittorrent iniciado, mas a WebUI não respondeu dentro do tempo limite.");
        }
        finally
        {
            _opLock.Release();
        }
    }

    public bool EncerrarSeGerenciado(Func<bool> encerrarApiCallback)
    {
        _opLock.Wait();
        try
        {
            return EncerrarProcessoGerenciadoSemLock(encerrarApiCallback);
        }
        finally
        {
            _opLock.Release();
        }
    }

    public async Task<bool> EncerrarSeGerenciadoAsync(
        Func<CancellationToken, Task<bool>> encerrarApiCallbackAsync,
        CancellationToken ct = default)
    {
        await _opLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!_iniciadoPeloAce)
            {
                return false;
            }
            var okApi = false;
            try
            {
                okApi = await encerrarApiCallbackAsync(ct).ConfigureAwait(false);
            }
            catch
            {
                okApi = false;
            }
            return FinalizarProcessoGerenciadoSemLock(okApi);
        }
        finally
        {
            _opLock.Release();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        _opLock.Wait();
        try
        {
            EncerrarProcessoGerenciadoSemLock(() => false);
        }
        finally
        {
            _opLock.Release();
            _opLock.Dispose();
        }
    }

    private bool EncerrarProcessoGerenciadoSemLock(Func<bool> encerrarApiCallback)
    {
        if (!_iniciadoPeloAce)
        {
            return false;
        }

        var okApi = false;
        try
        {
            okApi = encerrarApiCallback();
        }
        catch
        {
            okApi = false;
        }

        return FinalizarProcessoGerenciadoSemLock(okApi);
    }

    private bool FinalizarProcessoGerenciadoSemLock(bool okApi)
    {
        if (!_iniciadoPeloAce)
        {
            return false;
        }

        var proc = _processo;
        _iniciadoPeloAce = false;
        _processo = null;

        if (proc is null)
        {
            return okApi;
        }

        try
        {
            if (okApi && !proc.HasExited)
            {
                try { proc.WaitForExit(3500); } catch { }
            }

            if (!proc.HasExited)
            {
                try
                {
                    if (proc.CloseMainWindow())
                    {
                        proc.WaitForExit(1500);
                    }
                }
                catch { }
            }

            if (!proc.HasExited)
            {
                try
                {
                    proc.Kill(entireProcessTree: true);
                    proc.WaitForExit(1500);
                }
                catch { }
            }

            return proc.HasExited || okApi;
        }
        finally
        {
            try { proc.Dispose(); } catch { }
        }
    }

    private static ResultadoSondaWebUi SondaWebUiGerenciadaAtiva(int porta, string usuario, string senha)
    {
        try
        {
            using var handler = new HttpClientHandler { UseCookies = false };
            using var http = new HttpClient(handler) { Timeout = TimeSpan.FromMilliseconds(2000) };
            using var req = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{porta}/api/v2/auth/login")
            {
                Content = new FormUrlEncodedContent(
                [
                    new("username", usuario),
                    new("password", senha),
                ]),
            };
            using var resp = http.Send(req);
            if (!resp.IsSuccessStatusCode)
            {
                return ResultadoSondaWebUi.Recusada;
            }
            using var reader = new StreamReader(resp.Content.ReadAsStream());
            var body = reader.ReadToEnd().Trim();
            return string.Equals(body, "Ok.", StringComparison.OrdinalIgnoreCase)
                ? ResultadoSondaWebUi.Confirmada
                : ResultadoSondaWebUi.Recusada;
        }
        catch (OperationCanceledException)
        {
            return ResultadoSondaWebUi.SemResposta;
        }
        catch
        {
            return ResultadoSondaWebUi.Recusada;
        }
    }

    private static bool PortaLoopbackLivre(int porta)
    {
        try
        {
            using var listener = new TcpListener(IPAddress.Loopback, porta);
            listener.Start();
            listener.Stop();
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static int ExtrairPortaUrl(string? url, int padrao)
    {
        if (Uri.TryCreate((url ?? string.Empty).Trim(), UriKind.Absolute, out var uri) && uri.Port is >= 1 and <= 65535)
        {
            return uri.Port;
        }
        return padrao;
    }

    private static Process? LancarProcessoMinimizado(IReadOnlyList<string> cmd)
    {
        var psi = new ProcessStartInfo
        {
            FileName = cmd[0],
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Minimized,
        };
        for (var i = 1; i < cmd.Count; i++)
        {
            psi.ArgumentList.Add(cmd[i]);
        }
        return Process.Start(psi);
    }
}
