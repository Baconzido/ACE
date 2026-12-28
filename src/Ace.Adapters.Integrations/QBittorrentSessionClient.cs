using System.Net;
using System.Net.Sockets;
using Ace.Domain;

namespace Ace.Adapters.Integrations;

/// <summary>Gerencia sessão HTTP autenticada da WebUI do qBittorrent com controle atômico de geração.</summary>
internal sealed class QBittorrentSessionClient : IDisposable
{
    private readonly string _url;
    private readonly string? _originHeader;
    private readonly string _username;
    private readonly string _password;
    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;
    private readonly bool _verificarPortaLocalTcp;
    private readonly SemaphoreSlim _authLock = new(1, 1);
    private long _authGeneration;

    public QBittorrentSessionClient(
        string url,
        string username,
        string password,
        HttpClient? httpClient,
        TimeSpan? timeout,
        bool? verificarPortaLocalTcp)
    {
        _url = url;
        _originHeader = Uri.TryCreate(url, UriKind.Absolute, out var uri)
            ? uri.GetLeftPart(UriPartial.Authority)
            : null;
        _username = username;
        _password = password;
        _ownsHttpClient = httpClient is null;
        _verificarPortaLocalTcp = verificarPortaLocalTcp ?? (httpClient is null);

        if (httpClient is not null)
        {
            _httpClient = httpClient;
        }
        else
        {
            var handler = new HttpClientHandler
            {
                UseCookies = true,
                CookieContainer = new CookieContainer(),
            };
            _httpClient = new HttpClient(handler)
            {
                Timeout = timeout ?? TimeSpan.FromSeconds(3),
            };
        }
    }

    public string BaseUrl => _url;

    public void InvalidarSessao() => Interlocked.Exchange(ref _authGeneration, 0);

    public async Task<DiagnosticoConexaoDownloader> DiagnosticarConexaoAsync(CancellationToken ct)
    {
        if (_verificarPortaLocalTcp && !await PortaLocalAcessivelAsync(_url, ct).ConfigureAwait(false))
        {
            InvalidarSessao();
            return new DiagnosticoConexaoDownloader(
                false,
                StatusConexaoDownloader.OfflineRecusado,
                "qBittorrent fechado ou WebUI desativada na porta configurada.",
                UrlTestada: _url);
        }

        try
        {
            using var resp = await EnviarAutenticadoAsync(
                () => new HttpRequestMessage(HttpMethod.Get, $"{_url}/api/v2/app/version"),
                ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                return ClassificarStatusHttp(resp.StatusCode, body);
            }
            var versao = (await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false)).Trim();
            return new DiagnosticoConexaoDownloader(
                true,
                StatusConexaoDownloader.Conectado,
                "Conexão estabelecida com sucesso!",
                string.IsNullOrEmpty(versao) ? null : versao,
                _url);
        }
        catch (QBAuthException authExc)
        {
            return new DiagnosticoConexaoDownloader(
                false,
                authExc.Codigo,
                authExc.Message,
                UrlTestada: _url);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exc)
        {
            return ClassificarExcecao(exc);
        }
    }

    public async Task<HttpResponseMessage> EnviarAutenticadoAsync(
        Func<HttpRequestMessage> requestFactory,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var geracao = Interlocked.Read(ref _authGeneration);
        if (geracao == 0)
        {
            await ReautenticarAsync(0, ct).ConfigureAwait(false);
            geracao = Interlocked.Read(ref _authGeneration);
        }

        using var req1 = CriarComHeadersCsrf(requestFactory());
        var resp = await _httpClient.SendAsync(req1, ct).ConfigureAwait(false);
        if (resp.StatusCode == HttpStatusCode.Forbidden)
        {
            resp.Dispose();
            await ReautenticarAsync(geracao, ct).ConfigureAwait(false);
            using var req2 = CriarComHeadersCsrf(requestFactory());
            resp = await _httpClient.SendAsync(req2, ct).ConfigureAwait(false);
        }
        return resp;
    }

    private async Task ReautenticarAsync(long geracaoObservada, CancellationToken ct)
    {
        await _authLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // Se outra thread já concluiu a reautenticação após a geração observada, reaproveita a sessão.
            if (Interlocked.Read(ref _authGeneration) > geracaoObservada)
            {
                return;
            }

            using var loginReq = CriarComHeadersCsrf(new HttpRequestMessage(HttpMethod.Post, $"{_url}/api/v2/auth/login")
            {
                Content = new FormUrlEncodedContent(
                [
                    new("username", _username),
                    new("password", _password),
                ]),
            });
            using var loginResp = await _httpClient.SendAsync(loginReq, ct).ConfigureAwait(false);
            var body = await loginResp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

            if (loginResp.StatusCode == HttpStatusCode.Forbidden)
            {
                var banido = body.Contains("ban", StringComparison.OrdinalIgnoreCase)
                    || body.Contains("too many", StringComparison.OrdinalIgnoreCase);
                throw new QBAuthException(
                    banido ? StatusConexaoDownloader.IpBanido : StatusConexaoDownloader.AuthInvalida,
                    banido
                        ? "IP bloqueado temporariamente pelo qBittorrent após tentativas inválidas."
                        : "Usuário ou senha inválidos na WebUI do qBittorrent.");
            }
            if (loginResp.StatusCode == HttpStatusCode.Unauthorized
                || body.Trim().Equals("Fails.", StringComparison.OrdinalIgnoreCase))
            {
                throw new QBAuthException(
                    StatusConexaoDownloader.AuthInvalida,
                    "Usuário ou senha inválidos na WebUI do qBittorrent.");
            }
            if (!loginResp.IsSuccessStatusCode)
            {
                var diag = ClassificarStatusHttp(loginResp.StatusCode, body);
                throw new QBAuthException(diag.Codigo, diag.Mensagem);
            }
            Interlocked.Increment(ref _authGeneration);
        }
        finally
        {
            _authLock.Release();
        }
    }

    private HttpRequestMessage CriarComHeadersCsrf(HttpRequestMessage req)
    {
        if (!string.IsNullOrEmpty(_originHeader))
        {
            req.Headers.TryAddWithoutValidation("Origin", _originHeader);
            req.Headers.TryAddWithoutValidation("Referer", _originHeader);
        }
        return req;
    }

    private DiagnosticoConexaoDownloader ClassificarStatusHttp(HttpStatusCode status, string body)
    {
        if (status == HttpStatusCode.Forbidden
            && (body.Contains("ban", StringComparison.OrdinalIgnoreCase) || body.Contains("too many", StringComparison.OrdinalIgnoreCase)))
        {
            return new DiagnosticoConexaoDownloader(
                false, StatusConexaoDownloader.IpBanido,
                "IP bloqueado temporariamente pelo qBittorrent após tentativas inválidas.", UrlTestada: _url);
        }
        if (status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            return new DiagnosticoConexaoDownloader(
                false, StatusConexaoDownloader.AuthInvalida,
                "Usuário ou senha inválidos na WebUI do qBittorrent.", UrlTestada: _url);
        }
        if (status == HttpStatusCode.NotFound || (int)status >= 400)
        {
            return new DiagnosticoConexaoDownloader(
                false, StatusConexaoDownloader.PortaOutroServico,
                "A porta configurada respondeu, mas não parece ser uma WebUI válida do qBittorrent.", UrlTestada: _url);
        }
        return new DiagnosticoConexaoDownloader(
            false, StatusConexaoDownloader.ErroDesconhecido,
            "Não foi possível conectar ao qBittorrent.", UrlTestada: _url);
    }

    private DiagnosticoConexaoDownloader ClassificarExcecao(Exception exc)
    {
        if (exc is TaskCanceledException or TimeoutException)
        {
            return new DiagnosticoConexaoDownloader(
                false, StatusConexaoDownloader.Timeout,
                "Tempo esgotado ao aguardar resposta da WebUI do qBittorrent.", UrlTestada: _url);
        }
        if (exc is HttpRequestException hre && hre.InnerException is SocketException)
        {
            return new DiagnosticoConexaoDownloader(
                false, StatusConexaoDownloader.OfflineRecusado,
                "qBittorrent fechado ou WebUI desativada na porta configurada.", UrlTestada: _url);
        }
        var msg = exc.Message.ToLowerInvariant();
        if (msg.Contains("refused") || msg.Contains("recusou") || exc is HttpRequestException)
        {
            return new DiagnosticoConexaoDownloader(
                false, StatusConexaoDownloader.OfflineRecusado,
                "qBittorrent fechado ou WebUI desativada na porta configurada.", UrlTestada: _url);
        }
        return new DiagnosticoConexaoDownloader(
            false, StatusConexaoDownloader.ErroDesconhecido,
            "Não foi possível conectar ao qBittorrent.", UrlTestada: _url);
    }

    private static async Task<bool> PortaLocalAcessivelAsync(string url, CancellationToken ct)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return true;
        }
        var host = uri.DnsSafeHost.ToLowerInvariant();
        if (host is not ("127.0.0.1" or "localhost" or "::1"))
        {
            return true;
        }
        var porta = uri.Port > 0 ? uri.Port : (uri.Scheme == "https" ? 443 : 80);
        try
        {
            using var tcp = new TcpClient();
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(600);
            await tcp.ConnectAsync(host, porta, timeoutCts.Token).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return false;
        }
    }

    public void Dispose()
    {
        _authLock.Dispose();
        if (_ownsHttpClient)
        {
            _httpClient.Dispose();
        }
    }

    private sealed class QBAuthException(StatusConexaoDownloader codigo, string message) : Exception(message)
    {
        public StatusConexaoDownloader Codigo { get; } = codigo;
    }
}
