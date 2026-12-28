using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Ace.Adapters.Integrations;
using Ace.Adapters.Persistence;

namespace Ace.Adapters.Tests;

public sealed class TranslateAndGithubAdapterTests : IDisposable
{
    private readonly string _tempDir;

    public TranslateAndGithubAdapterTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"ace_gh_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task GoogleTranslateAdapter_AbreDisjuntorEm429ERecuperaAposCooldown()
    {
        var agora = new DateTimeOffset(2025, 1, 1, 12, 0, 0, TimeSpan.Zero);
        var retornar429 = true;
        var handler = new StubHttpMessageHandler((_, _) =>
        {
            if (retornar429)
            {
                return new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            }
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""[[["Olá mundo.", "Hello world."]]]""", Encoding.UTF8, "application/json"),
            };
        });

        using var httpClient = new HttpClient(handler);
        using var adapter = new GoogleTranslateAdapter(
            httpClient: httpClient,
            cooldown: TimeSpan.FromSeconds(60),
            nowProvider: () => agora,
            delayAsync: (_, _) => Task.CompletedTask);

        Assert.Null(await adapter.TraduzirTextoAsync("Hello world."));
        Assert.False(adapter.EstaDisponivel());

        // Avança relógio além do cooldown
        agora = agora.AddSeconds(61);
        retornar429 = false;
        Assert.True(adapter.EstaDisponivel());
        Assert.Equal("Olá mundo.", await adapter.TraduzirTextoAsync("Hello world."));
    }

    [Fact]
    public void GithubReleaseAdapter_ValidaHostsGithubEChecksumsSha256()
    {
        GithubReleaseAdapter.ValidarUrlGithubHttps("https://github.com/CaioRosa96/Omnime/releases/download/v1.9.0/ACE.zip");
        Assert.Throws<InvalidOperationException>(() =>
            GithubReleaseAdapter.ValidarUrlGithubHttps("http://github.com/CaioRosa96/Omnime"));
        Assert.Throws<InvalidOperationException>(() =>
            GithubReleaseAdapter.ValidarUrlGithubHttps("https://evil.example.com/ACE.zip"));

        var arquivo = Path.Combine(_tempDir, "ACE-v2.0.0-win64.zip");
        File.WriteAllBytes(arquivo, "conteudo-teste"u8.ToArray());
        var hash = GithubReleaseAdapter.CalcularSha256Arquivo(arquivo);

        var sums = $"{hash}  dist/ACE-v2.0.0-win64.zip\n";
        Assert.Equal(hash, GithubReleaseAdapter.ExtrairSha256DoChecksumFile(sums, "ACE-v2.0.0-win64.zip"));
        Assert.True(GithubReleaseAdapter.VerificarSha256(arquivo, $"sha256:{hash}"));
        Assert.False(GithubReleaseAdapter.VerificarSha256(arquivo, new string('0', 64)));
    }

    [Fact]
    public async Task GoogleTranslateAdapter_AbreDisjuntorEm403ELimitaHalfOpenAUmaSonda()
    {
        var agora = new DateTimeOffset(2025, 1, 1, 12, 0, 0, TimeSpan.Zero);
        var chamadas = 0;
        var modo403 = true;
        var sondaEntrou = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var liberarSonda = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var handler = new StubHttpMessageHandler(async (_, _) =>
        {
            var n = Interlocked.Increment(ref chamadas);
            if (modo403)
            {
                return new HttpResponseMessage(HttpStatusCode.Forbidden);
            }
            if (n == 2)
            {
                sondaEntrou.TrySetResult();
                await liberarSonda.Task;
            }
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""[[["Olá.", "Hello."]]]""", Encoding.UTF8, "application/json"),
            };
        });

        using var httpClient = new HttpClient(handler);
        using var adapter = new GoogleTranslateAdapter(
            httpClient: httpClient,
            cooldown: TimeSpan.FromSeconds(60),
            nowProvider: () => agora,
            delayAsync: (_, _) => Task.CompletedTask);

        Assert.Null(await adapter.TraduzirTextoAsync("Hello."));
        Assert.False(adapter.EstaDisponivel());
        Assert.Equal(1, chamadas);

        agora = agora.AddSeconds(61);
        modo403 = false;

        var sonda = adapter.TraduzirTextoAsync("Hello.");
        await sondaEntrou.Task;

        // Enquanto a sonda half-open está em voo, chamada concorrente não dispara segunda requisição HTTP.
        Assert.Null(await adapter.TraduzirTextoAsync("Hello."));
        Assert.Equal(2, chamadas);

        liberarSonda.TrySetResult();
        Assert.Equal("Olá.", await sonda);
    }

    [Fact]
    public void SynopsisCacheStore_UsaSha256ELeEntradasLegadasSha1()
    {
        var cachePath = Path.Combine(_tempDir, "sinopses_pt_cache.json");
        var textoOrig = "A story about an elf mage.";
        var sha1Legado = Convert.ToHexStringLower(SHA1.HashData(Encoding.UTF8.GetBytes(textoOrig)))[..12];

        File.WriteAllText(cachePath, $$$"""{"101":{"hash":"{{{sha1Legado}}}","pt":"Uma história legada."}}""");
        var store = new SynopsisCacheStore(cacheFilePath: cachePath);
        Assert.Equal("Uma história legada.", store.Obter(101, textoOrig));

        var textoNovo = "A brand new synopsis.";
        store.Salvar(202, textoNovo, "Uma nova sinopse.");
        Assert.Equal("Uma nova sinopse.", store.Obter(202, textoNovo));

        var jsonGravado = File.ReadAllText(cachePath);
        var sha256Esperado = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(textoNovo)));
        Assert.Contains(sha256Esperado, jsonGravado, StringComparison.Ordinal);
    }

    [Fact]
    public void SemVerHelper_OrdenaPreReleasesSemVer2()
    {
        Assert.True(SemVerHelper.VersaoMaisRecente("2.0.0", "2.0.0-rc.2"));
        Assert.True(SemVerHelper.VersaoMaisRecente("2.0.0-rc.2", "2.0.0-rc.1"));
        Assert.True(SemVerHelper.VersaoMaisRecente("2.0.0-rc.1", "2.0.0-beta.10"));
        Assert.True(SemVerHelper.VersaoMaisRecente("2.0.0-beta.10", "2.0.0-beta.2"));
        Assert.False(SemVerHelper.VersaoMaisRecente("2.0.0-beta.2", "2.0.0-beta.10"));
        Assert.False(SemVerHelper.VersaoMaisRecente("2.0.0-rc.1", "2.0.0-rc.1"));
    }

    [Fact]
    public void GithubDownloadHelper_BloqueiaZipBombPorCotaDeBytes()
    {
        var zipPath = Path.Combine(_tempDir, "bomb.zip");
        using (var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            var entry = archive.CreateEntry("grande.bin");
            using var s = entry.Open();
            s.Write(new byte[2048]);
        }

        var destino = Path.Combine(_tempDir, "ext_bomb");
        Assert.Throws<InvalidOperationException>(() =>
            GithubDownloadHelper.ExtrairZipSeguro(zipPath, destino, maxBytesDescompactados: 1024));
    }
}
