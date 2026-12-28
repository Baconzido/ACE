using System.Net;
using System.Text;
using Ace.Adapters.Integrations;
using Ace.Domain;

namespace Ace.Adapters.Tests;

public sealed class QBittorrentWebUiAdapterTests
{
    [Fact]
    public void ExtrairHashDeMagnet_SuportaHex40EBase32()
    {
        var hex = "0123456789ABCDEF0123456789ABCDEF01234567";
        Assert.Equal(hex.ToLowerInvariant(), QBittorrentWebUiAdapter.ExtrairHashDeMagnet($"magnet:?xt=urn:btih:{hex}&dn=Teste"));

        var base32 = "MFRGGZDFMZTWQ2LKNNWG23TPOBYXE43U";
        var extraido = QBittorrentWebUiAdapter.ExtrairHashDeMagnet($"magnet:?xt=urn:btih:{base32}");
        Assert.NotNull(extraido);
        Assert.Equal(40, extraido!.Length);
    }

    [Fact]
    public async Task FluxoWebUi_LoginLoteArquivosEPrioridadeSeletiva()
    {
        var handler = new StubHttpMessageHandler((req, _) =>
        {
            var url = req.RequestUri!.PathAndQuery;
            if (url == "/api/v2/auth/login")
            {
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("Ok.") };
            }
            if (url == "/api/v2/app/version")
            {
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("v5.0.0") };
            }
            if (url.StartsWith("/api/v2/torrents/info", StringComparison.Ordinal))
            {
                var json = """
                    [{"hash":"aaaa1111aaaa1111aaaa1111aaaa1111aaaa1111","name":"Anime Batch","state":"uploading","progress":1.0,"save_path":"D:\\Temp","content_path":"D:\\Temp\\Anime","amount_left":0}]
                    """;
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
            }
            if (url.StartsWith("/api/v2/torrents/files", StringComparison.Ordinal))
            {
                var json = """
                    [
                      {"index":0,"name":"Anime - 01.mkv","size":500000000,"progress":1.0,"priority":1},
                      {"index":1,"name":"Anime - 02.mkv","size":510000000,"progress":0.0,"priority":0}
                    ]
                    """;
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
            }
            if (url == "/api/v2/torrents/filePrio")
            {
                return new HttpResponseMessage(HttpStatusCode.OK);
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using var httpClient = new HttpClient(handler);
        using var qb = new QBittorrentWebUiAdapter(
            "http://127.0.0.1:18080",
            "ace",
            "secret",
            httpClient: httpClient,
            verificarPortaLocalTcp: false,
            obterTamanhoArquivoLocal: _ => 500_000_000L);

        var diag = await qb.DiagnosticarConexaoAsync();
        Assert.True(diag.Ok);
        Assert.Equal(StatusConexaoDownloader.Conectado, diag.Codigo);
        Assert.Equal("v5.0.0", diag.VersaoApp);

        var hash = "aaaa1111aaaa1111aaaa1111aaaa1111aaaa1111";
        var lote = await qb.ObterStatusTorrentsEmLoteAsync([hash]);
        Assert.True(lote.ContainsKey(hash));

        Assert.True(await qb.EstaConcluidoParaProcessamentoAsync(hash, 1.0));
        Assert.False(await qb.EstaConcluidoParaProcessamentoAsync(hash, 2.0));
        Assert.True(await qb.DefinirPrioridadeArquivosAsync(hash, [1], 1));
    }

    [Fact]
    public async Task DiagnosticarConexao_ClassificaAuthInvalidaIpBanidoETimeout()
    {
        var handlerAuth = new StubHttpMessageHandler((_, _) =>
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("Fails.") });
        using var httpAuth = new HttpClient(handlerAuth);
        using var qbAuth = new QBittorrentWebUiAdapter("http://127.0.0.1:18080", httpClient: httpAuth, verificarPortaLocalTcp: false);
        var dAuth = await qbAuth.DiagnosticarConexaoAsync();
        Assert.False(dAuth.Ok);
        Assert.Equal(StatusConexaoDownloader.AuthInvalida, dAuth.Codigo);

        var handlerBan = new StubHttpMessageHandler((_, _) =>
            new HttpResponseMessage(HttpStatusCode.Forbidden) { Content = new StringContent("Your IP address is banned") });
        using var httpBan = new HttpClient(handlerBan);
        using var qbBan = new QBittorrentWebUiAdapter("http://127.0.0.1:18080", httpClient: httpBan, verificarPortaLocalTcp: false);
        var dBan = await qbBan.DiagnosticarConexaoAsync();
        Assert.Equal(StatusConexaoDownloader.IpBanido, dBan.Codigo);

        var handlerTimeout = new StubHttpMessageHandler(
            new Func<HttpRequestMessage, int, HttpResponseMessage>((_, _) => throw new TaskCanceledException("timeout")));
        using var httpTimeout = new HttpClient(handlerTimeout);
        using var qbTimeout = new QBittorrentWebUiAdapter("http://127.0.0.1:18080", httpClient: httpTimeout, verificarPortaLocalTcp: false);
        var dTimeout = await qbTimeout.DiagnosticarConexaoAsync();
        Assert.Equal(StatusConexaoDownloader.Timeout, dTimeout.Codigo);
    }

    [Fact]
    public async Task ReautenticacaoConcorrente_10ChamadasCom403_DisparaApenasUmLoginEEnviaRefererOrigin()
    {
        var loginCount = 0;
        var primeiraOnda = 1;
        var barreira = new Barrier(10);
        var referers = new global::System.Collections.Concurrent.ConcurrentBag<string?>();
        var origins = new global::System.Collections.Concurrent.ConcurrentBag<string?>();
        var hash = "bbbb2222bbbb2222bbbb2222bbbb2222bbbb2222";

        var handler = new StubHttpMessageHandler(async (req, _) =>
        {
            referers.Add(req.Headers.Referrer?.ToString().TrimEnd('/'));
            origins.Add(req.Headers.TryGetValues("Origin", out var vals) ? vals.FirstOrDefault()?.TrimEnd('/') : null);

            var url = req.RequestUri!.PathAndQuery;
            if (url == "/api/v2/auth/login")
            {
                var n = Interlocked.Increment(ref loginCount);
                if (n >= 2)
                {
                    await Task.Delay(50);
                }
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("Ok.") };
            }
            if (url.StartsWith("/api/v2/torrents/info", StringComparison.Ordinal))
            {
                if (Volatile.Read(ref primeiraOnda) == 1)
                {
                    barreira.SignalAndWait(TimeSpan.FromSeconds(5));
                    Interlocked.Exchange(ref primeiraOnda, 0);
                    return new HttpResponseMessage(HttpStatusCode.Forbidden);
                }
                var json = $$"""
                    [{"hash":"{{hash}}","name":"Anime","state":"uploading","progress":1.0,"save_path":"D:\\Temp","content_path":"D:\\Temp\\Anime","amount_left":0}]
                    """;
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using var httpClient = new HttpClient(handler);
        using var qb = new QBittorrentWebUiAdapter(
            "http://127.0.0.1:18080",
            "ace",
            "secret",
            httpClient: httpClient,
            verificarPortaLocalTcp: false);

        // Login inicial
        var initHandler = await qb.DiagnosticarConexaoAsync();
        Assert.False(initHandler.Ok); // /app/version retorna 404, mas login inicial ocorreu (loginCount == 1)
        Assert.Equal(1, loginCount);

        // Dispara 10 chamadas concorrentes que recebem 403 simultaneamente
        var tarefas = Enumerable.Range(0, 10)
            .Select(_ => qb.ObterStatusTorrentAsync(hash))
            .ToArray();
        var resultados = await Task.WhenAll(tarefas);

        Assert.All(resultados, r => Assert.NotNull(r));
        Assert.Equal(2, loginCount); // 1 login inicial + exatamente 1 reautenticacao na rajada de 10 403s
        Assert.All(referers, r => Assert.Equal("http://127.0.0.1:18080", r));
        Assert.All(origins, o => Assert.Equal("http://127.0.0.1:18080", o));
    }

    [Fact]
    public async Task Operacoes_PropagamOperationCanceledException()
    {
        var handler = new StubHttpMessageHandler((_, _) =>
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("Ok.") });
        using var httpClient = new HttpClient(handler);
        using var qb = new QBittorrentWebUiAdapter(
            "http://127.0.0.1:18080",
            httpClient: httpClient,
            verificarPortaLocalTcp: false);

        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => qb.ListarTodosTorrentsAsync(cts.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => qb.ObterStatusTorrentAsync("abcd", cts.Token));
    }

    [Fact]
    public async Task EstaConcluidoParaProcessamento_FazApenasUmaChamadaTorrentsInfo()
    {
        var infoCalls = 0;
        var hash = "cccc3333cccc3333cccc3333cccc3333cccc3333";
        var handler = new StubHttpMessageHandler((req, _) =>
        {
            var url = req.RequestUri!.PathAndQuery;
            if (url == "/api/v2/auth/login")
            {
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("Ok.") };
            }
            if (url.StartsWith("/api/v2/torrents/info", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref infoCalls);
                var json = $$"""
                    [{"hash":"{{hash}}","name":"Anime Single","state":"uploading","progress":1.0,"save_path":"D:\\Temp","content_path":"D:\\Temp\\Anime - 01.mkv","amount_left":0}]
                    """;
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
            }
            if (url.StartsWith("/api/v2/torrents/files", StringComparison.Ordinal))
            {
                const string json = "[]";
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using var httpClient = new HttpClient(handler);
        using var qb = new QBittorrentWebUiAdapter(
            "http://127.0.0.1:18080",
            httpClient: httpClient,
            verificarPortaLocalTcp: false,
            obterTamanhoArquivoLocal: _ => 1024L);

        infoCalls = 0;
        Assert.True(await qb.EstaConcluidoParaProcessamentoAsync(hash, 1.0));
        Assert.Equal(1, infoCalls);

        infoCalls = 0;
        Assert.True(await qb.EstaConcluidoParaProcessamentoAsync(hash, null));
        Assert.Equal(1, infoCalls);
    }

    [Fact]
    public async Task ListarArquivosTorrent_BloqueiaPathTraversalForaDeSavePath()
    {
        var hash = "dddd4444dddd4444dddd4444dddd4444dddd4444";
        var savePath = Path.Combine(Path.GetTempPath(), "ace_safe_save");
        var savePathJson = savePath.Replace("\\", "\\\\");
        var handler = new StubHttpMessageHandler((req, _) =>
        {
            var url = req.RequestUri!.PathAndQuery;
            if (url == "/api/v2/auth/login")
            {
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("Ok.") };
            }
            if (url.StartsWith("/api/v2/torrents/info", StringComparison.Ordinal))
            {
                var json = $$"""
                    [{"hash":"{{hash}}","name":"Anime","state":"uploading","progress":1.0,"save_path":"{{savePathJson}}","content_path":"{{savePathJson}}","amount_left":0}]
                    """;
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
            }
            if (url.StartsWith("/api/v2/torrents/files", StringComparison.Ordinal))
            {
                const string json = """
                    [
                      {"index":0,"name":"../../Windows/System32/evil.mkv","size":500,"progress":1.0,"priority":1},
                      {"index":1,"name":"Anime - 01.mkv","size":500000,"progress":1.0,"priority":1}
                    ]
                    """;
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using var httpClient = new HttpClient(handler);
        using var qb = new QBittorrentWebUiAdapter(
            "http://127.0.0.1:18080",
            httpClient: httpClient,
            verificarPortaLocalTcp: false);

        var arquivos = await qb.ListarArquivosTorrentAsync(hash);
        Assert.Single(arquivos);
        Assert.Equal("Anime - 01.mkv", arquivos[0].RelativePath);
    }
}
