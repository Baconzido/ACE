using System.Net;
using System.Text;
using Ace.Adapters.System;
using Ace.Domain;
using Ace.Ports;

namespace Ace.Adapters.Tests;

public sealed class TdlAndMpcHcAdapterTests : IDisposable
{
    private readonly string _tempDir;

    public TdlAndMpcHcAdapterTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"ace_sys_test_{Guid.NewGuid():N}");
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
    public async Task TdlCliSidecarAdapter_MontaComandoInjetaPathEMapeiaCodigosDeSaida()
    {
        var mkvDir = Path.Combine(_tempDir, "bin", "mkvtoolnix");
        var mkvExe = Path.Combine(mkvDir, "mkvmerge.exe");
        var tdlExe = Path.Combine(_tempDir, "bin", "TradutorLegendas", "tdl-cli.exe");
        Directory.CreateDirectory(mkvDir);
        Directory.CreateDirectory(Path.GetDirectoryName(tdlExe)!);
        File.WriteAllBytes(mkvExe, []);
        File.WriteAllBytes(tdlExe, []);

        global::System.Diagnostics.ProcessStartInfo? capturedPsi = null;
        var exitAtual = 0;
        var stdoutAtual = """{"status":"ok","output_video_path":"D:\\Biblioteca\\Frieren\\01.mkv"}""";

        var adapter = new TdlCliSidecarAdapter(
            tdlExe,
            diretorioBase: _tempDir,
            runner: (psi, _) =>
            {
                capturedPsi = psi;
                return Task.FromResult((exitAtual, stdoutAtual, string.Empty));
            });

        Assert.True(adapter.EstaDisponivel());
        Assert.True(adapter.MkvToolNixDisponivel());

        var req = new PostProcessRequest(@"D:\Temp\01.mkv", @"D:\Biblioteca\Frieren", "Frieren", 101, "pt-br", true);
        var resOk = await adapter.ProcessarEpisodioAsync(req);

        Assert.True(resOk.Success);
        Assert.Equal(@"D:\Biblioteca\Frieren\01.mkv", resOk.OutputVideoPath);
        Assert.NotNull(capturedPsi);
        Assert.Equal("1", capturedPsi!.Environment["PYTHONUTF8"]);
        Assert.Contains(mkvDir, capturedPsi.Environment["PATH"]);
        Assert.Contains("--headless", capturedPsi.ArgumentList);
        Assert.Contains("--enable-whisper", capturedPsi.ArgumentList);

        // Código 2: idioma já existente -> skipped_already_exists
        exitAtual = (int)CodigoSaidaCli.IgnoradoIdiomaExistente;
        stdoutAtual = string.Empty;
        var resSkip = await adapter.ProcessarEpisodioAsync(req);
        Assert.True(resSkip.Success);
        Assert.True(resSkip.SkippedAlreadyExists);

        // Código 3: erro transitório de rede -> should_retry
        exitAtual = (int)CodigoSaidaCli.ErroRedeOuDisjuntor;
        var resRetry = await adapter.ProcessarEpisodioAsync(req);
        Assert.False(resRetry.Success);
        Assert.True(resRetry.ShouldRetry);

        // Código 0 sem JSON válido -> erro fatal
        exitAtual = 0;
        stdoutAtual = "log sem json";
        var resSemJson = await adapter.ProcessarEpisodioAsync(req);
        Assert.False(resSemJson.Success);
        Assert.False(resSemJson.ShouldRetry);
    }

    [Fact]
    public async Task MpcHcWindowsAdapter_LeVariablesHtmlEFazFallbackParaIniPortatil()
    {
        var mpcExe = Path.Combine(_tempDir, "mpc-hc64.exe");
        var video = Path.Combine(_tempDir, "ep01.mkv");
        var ini = Path.Combine(_tempDir, "mpc-hc64.ini");
        File.WriteAllBytes(mpcExe, []);
        File.WriteAllBytes(video, []);
        File.WriteAllText(ini, $"[Settings]\nFile Name 0={video}\nFile Position 0=450000000\n");

        var retornarHtml = true;
        var handler = new StubHttpMessageHandler((_, _) =>
        {
            if (retornarHtml)
            {
                var html = $"""<p id="filepath">{video}</p><p id="position">120000</p><p id="duration">1440000</p><p id="state">2</p>""";
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(html, Encoding.UTF8, "text/html"),
                };
            }
            return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        });

        using var http = new HttpClient(handler);
        using var mpc = new MpcHcWindowsAdapter(mpcExe, httpClient: http, processStarter: _ => null);

        Assert.True(await mpc.ReproduzirAsync(video, 5000));
        var stOnline = await mpc.ObterStatusReproducaoAsync();
        Assert.True(stOnline.IsRunning);
        Assert.Equal(120_000, stOnline.PositionMs);
        Assert.Equal(1_440_000, stOnline.DurationMs);

        retornarHtml = false;
        var stFallback = await mpc.ObterStatusReproducaoAsync();
        Assert.False(stFallback.IsRunning);
        Assert.Equal(45_000, stFallback.PositionMs);
    }

    [Fact]
    public void DetectorFerramentas_RespeitaPrecedenciaPortatilEExtraToolDirs()
    {
        var extraDir = Path.Combine(_tempDir, "custom_tdl");
        Directory.CreateDirectory(extraDir);
        var pyScript = Path.Combine(extraDir, "TradutorLegendas26.py");
        var venvPy = Path.Combine(extraDir, "venv", "Scripts", "python.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(venvPy)!);
        File.WriteAllText(pyScript, "print('ok')");
        File.WriteAllBytes(venvPy, []);

        var detector = new DetectorFerramentas(
            _tempDir,
            envGetter: key => key == "ACE_EXTRA_TOOL_DIRS" ? extraDir : null);

        var detSistema = detector.DetectarTradutor();
        Assert.True(detSistema.Encontrado);
        Assert.Equal(DetectorFerramentas.OrigemSistema, detSistema.Origem);
        Assert.Equal(Path.GetFullPath(venvPy), detSistema.PythonPath);

        // Colocar binário portátil em bin/TradutorLegendas deve vencer a busca no sistema
        var portatil = Path.Combine(_tempDir, "bin", "TradutorLegendas", "tdl-cli.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(portatil)!);
        File.WriteAllBytes(portatil, []);

        var detPortatil = detector.DetectarTradutor();
        Assert.True(detPortatil.Encontrado);
        Assert.Equal(DetectorFerramentas.OrigemPortatil, detPortatil.Origem);
        Assert.Equal(Path.GetFullPath(portatil), detPortatil.Caminho);
    }

    [Fact]
    public async Task TdlCliSidecarAdapter_EncerraProcessoEmTimeoutReal()
    {
        var cmdPath = Path.Combine(_tempDir, "sleep_tdl.cmd");
        File.WriteAllText(cmdPath, "@echo off\r\nping -n 20 127.0.0.1 >nul\r\n");

        var adapter = new TdlCliSidecarAdapter(
            cmdPath,
            diretorioBase: _tempDir,
            timeout: TimeSpan.FromMilliseconds(200));

        var req = new PostProcessRequest(@"D:\Temp\01.mkv", @"D:\Biblioteca\Frieren", "Frieren", 101);
        var res = await adapter.ProcessarEpisodioAsync(req);

        Assert.False(res.Success);
        Assert.True(res.ShouldRetry);
        Assert.Contains("Timeout", res.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void MpcHcWindowsAdapter_LeIniPortatilEmUtf16Le()
    {
        var mpcExe = Path.Combine(_tempDir, "mpc-hc64.exe");
        var video = Path.Combine(_tempDir, "ep_utf16.mkv");
        var ini = Path.Combine(_tempDir, "mpc-hc64.ini");
        File.WriteAllBytes(mpcExe, []);
        File.WriteAllBytes(video, []);
        File.WriteAllText(ini, $"[Settings]\r\nFile Name 0={video}\r\nFile Position 0=600000000\r\n", Encoding.Unicode);

        Assert.Equal(60_000, MpcHcWindowsAdapter.LerPosicaoIniPortatil(mpcExe, video));
    }

    [Fact]
    public void DetectorFerramentas_DetectaDistTradutorEIdentificaExecutavelLegadoSemHeadless()
    {
        Assert.True(DetectorFerramentas.EhExecutavelTradutorLegadoSemHeadless(@"F:\TDL\dist\TaradutorLegendas\TaradutorLegendas.exe"));
        Assert.True(DetectorFerramentas.EhExecutavelTradutorLegadoSemHeadless("TradutorLegendas_Classico.exe"));
        Assert.False(DetectorFerramentas.EhExecutavelTradutorLegadoSemHeadless("TradutorLegendas.exe"));
        Assert.False(DetectorFerramentas.EhExecutavelTradutorLegadoSemHeadless("TradutorLegendas26.py"));

        var raiz = Path.Combine(_tempDir, "pai");
        var projeto = Path.Combine(raiz, "ACE");
        var exeDist = Path.Combine(raiz, "TDL", "dist", "TradutorLegendas", "TradutorLegendas.exe");
        Directory.CreateDirectory(projeto);
        Directory.CreateDirectory(Path.GetDirectoryName(exeDist)!);
        File.WriteAllBytes(exeDist, []);

        var det = new DetectorFerramentas(projeto, envGetter: _ => null).DetectarTradutor();
        Assert.True(det.Encontrado);
        Assert.Equal(Path.GetFullPath(exeDist), det.Caminho);
    }

    [Fact]
    public async Task MpcHcWindowsAdapter_PassaStartAntesDePlayParaRetomadaConfiavel()
    {
        var mpcExe = Path.Combine(_tempDir, "mpc-hc64.exe");
        var video = Path.Combine(_tempDir, "ep03.mkv");
        File.WriteAllBytes(mpcExe, []);
        File.WriteAllBytes(video, []);

        IReadOnlyList<string>? capturado = null;
        using var mpc = new MpcHcWindowsAdapter(mpcExe, processStarter: args => { capturado = args; return null; });

        Assert.True(await mpc.ReproduzirAsync(video, 120_000));
        Assert.NotNull(capturado);
        var lista = capturado!.ToList();
        var idxStart = lista.IndexOf("/start");
        var idxPlay = lista.IndexOf("/play");
        Assert.True(idxStart > 1, "Flag /start deve ser enviada após o caminho do vídeo.");
        Assert.Equal("120000", lista[idxStart + 1]);
        Assert.True(idxStart < idxPlay, "No clsid2/mpc-hc, /start <ms> deve preceder /play para garantir seek.");
    }

    [Fact]
    public void MpchcRegistryConfigurator_PreservaAcentosEJaponesEmUtf16LeComBomEPulaQuandoEmExecucao()
    {
        var pasta = Path.Combine(_tempDir, "mpc_utf16");
        Directory.CreateDirectory(pasta);
        var iniPath = Path.Combine(pasta, "mpc-hc64.ini");
        const string linhaEspecial = "File Name 0=D:\\Animes\\葬送のフリーレン - Episódio 01.mkv";
        File.WriteAllText(iniPath, $"[Settings]\r\n{linhaEspecial}\r\nEnableWebServer=0\r\n", Encoding.Unicode);

        MpchcRegistryConfigurator.GarantirConfigIniPortatil(pasta);

        var bytes = File.ReadAllBytes(iniPath);
        Assert.True(bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE, "mpc-hc64.ini deve preservar BOM UTF-16 LE.");
        var lido = File.ReadAllText(iniPath, Encoding.Unicode);
        Assert.Contains(linhaEspecial, lido, StringComparison.Ordinal);
        Assert.Contains("EnableWebServer=1", lido, StringComparison.Ordinal);
    }

    [Fact]
    public void TdlCliSidecarAdapter_PassaTituloComHifenUsandoSintaxeFlagIgualValor()
    {
        var tdlExe = Path.Combine(_tempDir, "tdl-cli.exe");
        File.WriteAllBytes(tdlExe, []);
        var adapter = new TdlCliSidecarAdapter(tdlExe, diretorioBase: _tempDir);

        var req = new PostProcessRequest(@"D:\Temp\01.mkv", @"D:\Biblioteca\Saki", "-Saki-", 101);
        var args = adapter.MontarArgumentos(req);

        Assert.Contains("--anime-title=-Saki-", args);
    }

    [Fact]
    public async Task MpcHcWindowsAdapter_TrataFilepathVazioComoIdleEToleraUrlInvalidaNoIni()
    {
        var mpcExe = Path.Combine(_tempDir, "mpc_idle.exe");
        var video = Path.Combine(_tempDir, "ep_idle.mkv");
        var ini = Path.Combine(_tempDir, "mpc_idle.ini");
        File.WriteAllBytes(mpcExe, []);
        File.WriteAllBytes(video, []);
        File.WriteAllText(ini, "[Settings]\r\nFile Name 0=http://invalid|url\r\nFile Position 0=12345\r\n");

        var handler = new StubHttpMessageHandler((_, _) =>
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""<p id="filepath"></p><p id="position">0</p><p id="duration">0</p><p id="state">0</p>""", Encoding.UTF8, "text/html"),
            });

        using var http = new HttpClient(handler);
        using var mpc = new MpcHcWindowsAdapter(mpcExe, httpClient: http, processStarter: _ => null);
        await mpc.ReproduzirAsync(video);

        var st = await mpc.ObterStatusReproducaoAsync();
        Assert.False(st.IsRunning);
        Assert.Equal(0, MpcHcWindowsAdapter.LerPosicaoIniPortatil(mpcExe, video));
    }

    [Fact]
    public void AceFileLogger_SanitizaCredenciaisERotacionaComWriterPersistente()
    {
        var pastaLogs = Path.Combine(_tempDir, "logs_sec");
        using (var logger = new AceFileLogger(pastaLogs, "INFO"))
        {
            logger.RegistrarLinha("12:00:00 [INFO] password=segredo123 api_key: abc999 http://admin:segredo@127.0.0.1:18080");
        }

        var arqLog = Assert.Single(Directory.GetFiles(pastaLogs, "ace_*.log"));
        var conteudo = File.ReadAllText(arqLog);
        Assert.DoesNotContain("segredo123", conteudo, StringComparison.Ordinal);
        Assert.DoesNotContain("abc999", conteudo, StringComparison.Ordinal);
        Assert.DoesNotContain("admin:segredo@", conteudo, StringComparison.Ordinal);
        Assert.Contains("***", conteudo, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("QBITTORRENT_PASSWORD=abc123X")]
    [InlineData("ANIMESCHEDULE_API_KEY=abc123X")]
    [InlineData("QbPassword = abc123X")]
    [InlineData("AnimescheduleApiKey: abc123X")]
    [InlineData("{\"password\":\"abc123X\"}")]
    [InlineData("password=\"frase com abc123X\"")]
    [InlineData("WebUI\\Password_PBKDF2=\"@ByteArray(abc123X)\"")]
    [InlineData("Authorization: Bearer abc123X")]
    [InlineData("Authorization: Basic abc123X")]
    public void SanitizarSegredos_MascaraFormatosUsadosEmEnvJsonECabecalhos(string linha)
    {
        var texto = AceFileLogger.SanitizarSegredos($"12:00:00 [INFO] {linha}");
        Assert.DoesNotContain("abc123X", texto, StringComparison.Ordinal);
        Assert.StartsWith("12:00:00 [INFO] ", texto, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("[INFO] Ciclo concluído (promovidos=2, buscados=3).")]
    [InlineData("[ERRO] Senha recusada pelo qBittorrent em http://127.0.0.1:18080")]
    [InlineData("[INFO] Tradução usou 1500 tokens: ok")]
    public void SanitizarSegredos_NaoAlteraLinhasSemSegredo(string linha)
        => Assert.Equal(linha, AceFileLogger.SanitizarSegredos(linha));

    [Fact]
    public void ConfiguracaoSistemaEResultadoPreparacaoQB_OcultamSegredosNoToString()
    {
        var cfg = new ConfiguracaoSistema
        {
            QbPassword = "minha-senha-super-secreta",
            AnimescheduleApiKey = "chave-api-secreta",
        };
        var cfgStr = cfg.ToString();
        Assert.DoesNotContain("minha-senha-super-secreta", cfgStr, StringComparison.Ordinal);
        Assert.DoesNotContain("chave-api-secreta", cfgStr, StringComparison.Ordinal);
        Assert.Contains("***", cfgStr, StringComparison.Ordinal);

        var prep = new ResultadoPreparacaoQB("http://127.0.0.1:18080", "ace", "outra-senha-secreta", 18080, "qb.ini");
        var prepStr = prep.ToString();
        Assert.DoesNotContain("outra-senha-secreta", prepStr, StringComparison.Ordinal);
        Assert.Contains("***", prepStr, StringComparison.Ordinal);
    }

    [Fact]
    public void DetectorFerramentas_IgnoraPySemVenvEPriorizaExeFuncional()
    {
        var pasta = Path.Combine(_tempDir, "bin", "TradutorLegendas");
        Directory.CreateDirectory(pasta);
        File.WriteAllText(Path.Combine(pasta, "TradutorLegendas26.py"), "print('sem venv')");
        var exePath = Path.Combine(pasta, "TradutorLegendas.exe");
        File.WriteAllBytes(exePath, []);

        var det = new DetectorFerramentas(_tempDir, envGetter: _ => null).DetectarTradutor();
        Assert.True(det.Encontrado);
        Assert.Equal(Path.GetFullPath(exePath), det.Caminho);
    }

    [Fact]
    public async Task WingetCliAdapter_ReconheceCodigoJaInstaladoComoSucesso()
    {
        var winget = new WingetCliAdapter((_, _) => Task.FromResult(unchecked((int)0x8A15002B)));
        Assert.True(await winget.InstalarViaWingetAsync(WingetCliAdapter.WingetIdMpchc));
    }

    [Fact]
    public void WindowsSystemLauncher_PermiteApenasHttpsOuHttpLoopbackEUsaAbsoluteUri()
    {
        Assert.Null(WindowsSystemLauncher.ValidarENormalizarUrl("http://evil.example.com/phish"));
        Assert.Null(WindowsSystemLauncher.ValidarENormalizarUrl("file:///C:/Windows/System32/cmd.exe"));
        Assert.Equal("http://127.0.0.1:18080/", WindowsSystemLauncher.ValidarENormalizarUrl("http://127.0.0.1:18080"));
        Assert.Equal("http://localhost:18080/", WindowsSystemLauncher.ValidarENormalizarUrl("http://localhost:18080"));
        Assert.Equal("http://[::1]:18080/", WindowsSystemLauncher.ValidarENormalizarUrl("http://[::1]:18080"));
        Assert.Equal("https://github.com/a%22b", WindowsSystemLauncher.ValidarENormalizarUrl("https://github.com/a%22b"));
    }
}
