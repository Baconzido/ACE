using global::System.IO.Compression;
using global::System.Net;
using global::System.Security.Cryptography;
using global::System.Text;
using Ace.Adapters.Integrations;
using Ace.Adapters.Persistence;
using Ace.Adapters.System;
using Ace.Desktop.Controllers;
using Ace.Desktop.Infra;
using Ace.Domain;
using Ace.Ports;
using Ace.Services;

namespace Ace.Adapters.Tests;

public sealed class UpdaterAndToolInstallerTests : IDisposable
{
    private readonly string _tempDir = Directory.CreateTempSubdirectory("ace_upd_test_").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    [Fact]
    public void SemVerHelper_ComparaVersoesPreReleaseEManifesto()
    {
        Assert.True(SemVerHelper.VersaoMaisRecente("v2.0.0", "1.9.0"));
        Assert.True(SemVerHelper.VersaoMaisRecente("v2.0.0", "2.0.0-rc.1"));
        Assert.False(SemVerHelper.VersaoMaisRecente("v2.0.0-rc.1", "2.0.0"));
        Assert.False(SemVerHelper.VersaoMaisRecente("v1.9.0", "1.9.0"));

        var tradDir = Path.Combine(_tempDir, "trad");
        SemVerHelper.GravarManifestoTradutor(tradDir, "v1.4.2", "tdl-cli.exe", "ABC123");
        var lido = SemVerHelper.LerManifestoTradutor(tradDir);
        Assert.Equal("1.4.2", lido["tag"]);
        Assert.Equal("tdl-cli.exe", lido["asset"]);
        Assert.Equal("abc123", lido["sha256"]);
    }

    [Fact]
    public void GithubReleaseAdapter_ExtrairZipSeguro_BloqueiaZipSlip()
    {
        var zipPath = Path.Combine(_tempDir, "malicioso.zip");
        using (var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            var entry = archive.CreateEntry("../evil.exe");
            using var w = new StreamWriter(entry.Open());
            w.Write("malicious");
        }

        var destino = Path.Combine(_tempDir, "ext");
        Assert.Throws<InvalidOperationException>(() => GithubReleaseAdapter.ExtrairZipSeguro(zipPath, destino));
    }

    [Fact]
    public async Task AceUpdaterAdapter_RejeitaHashAusenteEDivergenteEPreparaValido()
    {
        var zipBytes = CriarZipPacoteAceValido();
        var shaReal = Convert.ToHexStringLower(SHA256.HashData(zipBytes));

        var handler = new StubHttpMessageHandler((req, _) =>
        {
            var url = req.RequestUri!.ToString();
            if (url.EndsWith("releases/latest", StringComparison.Ordinal))
            {
                var json = $$"""
                {
                  "tag_name": "v2.1.0",
                  "html_url": "https://github.com/CaioRosa96/Omnime/releases/tag/v2.1.0",
                  "body": "Notas",
                  "assets": [
                    {"name": "ACE-v2.1.0-win64.zip", "browser_download_url": "https://github.com/CaioRosa96/Omnime/releases/download/v2.1.0/ACE-v2.1.0-win64.zip"},
                    {"name": "SHA256SUMS.txt", "browser_download_url": "https://github.com/CaioRosa96/Omnime/releases/download/v2.1.0/SHA256SUMS.txt"}
                  ]
                }
                """;
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
            }
            if (url.EndsWith("SHA256SUMS.txt", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent($"{shaReal}  ACE-v2.1.0-win64.zip\n", Encoding.UTF8) };
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(zipBytes) };
        });

        using var http = new HttpClient(handler);
        using var github = new GithubReleaseAdapter(http);
        var detector = new DetectorFerramentas(_tempDir);
        var installer = new SidecarToolInstaller(detector, github, new WingetCliAdapter());
        var appDir = Directory.CreateDirectory(Path.Combine(_tempDir, "app")).FullName;
        var updater = new AceUpdaterAdapter(detector, github, installer, appDir, executandoCompiladoOverride: true);

        var semSha = new ResultadoVerificacaoAtualizacao("ace", "2.0.0", "2.1.0", true, true, "", "https://github.com/CaioRosa96/Omnime/releases/download/v2.1.0/ACE-v2.1.0-win64.zip", "ACE-v2.1.0-win64.zip", "");
        await Assert.ThrowsAsync<InvalidOperationException>(() => updater.PrepararAtualizacaoAceAsync(semSha));

        var shaErrado = semSha with { Sha256Esperado = new string('0', 64) };
        await Assert.ThrowsAsync<InvalidOperationException>(() => updater.PrepararAtualizacaoAceAsync(shaErrado));

        var verif = await updater.VerificarAtualizacaoAceAsync("2.0.0-rc.1");
        Assert.True(verif.Disponivel);
        Assert.True(verif.PodeAutoAtualizar);
        Assert.Equal(shaReal, verif.Sha256Esperado);

        var plano = await updater.PrepararAtualizacaoAceAsync(verif);
        Assert.True(File.Exists(Path.Combine(plano.DiretorioExtraido, "ACE.exe")));
        try { Directory.Delete(plano.DiretorioStaging, recursive: true); } catch { }
    }

    [Fact]
    public void OnedirUpdateHelper_PreservaDadosEFazRollbackEmFalha()
    {
        var appDir = Directory.CreateDirectory(Path.Combine(_tempDir, "app_rb")).FullName;
        var srcDir = Directory.CreateDirectory(Path.Combine(_tempDir, "src_rb")).FullName;

        File.WriteAllText(Path.Combine(appDir, "ACE.exe"), "v1");
        File.WriteAllText(Path.Combine(appDir, ".env"), "SECRET=1");
        File.WriteAllText(Path.Combine(appDir, "ace.db"), "db_data");
        Directory.CreateDirectory(Path.Combine(appDir, "Biblioteca"));
        File.WriteAllText(Path.Combine(appDir, "Biblioteca", "ep1.mkv"), "video");

        File.WriteAllText(Path.Combine(srcDir, "ACE.exe"), "v2");
        File.WriteAllText(Path.Combine(srcDir, "ACE.dll"), "dll_v2");

        Assert.Throws<IOException>(() =>
            OnedirUpdateHelper.AplicarSubstituicaoDiretaComRollback(appDir, srcDir, (_, dst) => !dst.EndsWith("ACE.dll", StringComparison.Ordinal)));

        Assert.Equal("v1", File.ReadAllText(Path.Combine(appDir, "ACE.exe")));
        Assert.False(File.Exists(Path.Combine(appDir, "ACE.dll")));
        Assert.Equal("SECRET=1", File.ReadAllText(Path.Combine(appDir, ".env")));

        OnedirUpdateHelper.AplicarSubstituicaoDiretaComRollback(appDir, srcDir);
        Assert.Equal("v2", File.ReadAllText(Path.Combine(appDir, "ACE.exe")));
        Assert.True(File.Exists(Path.Combine(appDir, "ACE.dll")));
        Assert.Equal("SECRET=1", File.ReadAllText(Path.Combine(appDir, ".env")));
        Assert.Equal("db_data", File.ReadAllText(Path.Combine(appDir, "ace.db")));
        Assert.True(File.Exists(Path.Combine(appDir, "Biblioteca", "ep1.mkv")));
    }

    [Fact]
    public void MpchcRegistryConfigurator_BloqueiaQuandoAtivoEAtualizaIniPortatil()
    {
        Assert.False(MpchcRegistryConfigurator.GarantirWebServerRegistroHkcu(
            (_, _) => Assert.Fail("Não deveria gravar com MPC-HC ativo"),
            () => true));

        string? chaveGravada = null;
        Assert.True(MpchcRegistryConfigurator.GarantirWebServerRegistroHkcu(
            (ch, _) => chaveGravada = ch,
            () => false));
        Assert.Equal(MpchcRegistryConfigurator.SubchaveRegistro, chaveGravada);

        var pastaIni = Directory.CreateDirectory(Path.Combine(_tempDir, "mpc")).FullName;
        var iniPath = Path.Combine(pastaIni, "mpc-hc64.ini");
        File.WriteAllText(iniPath, "[Settings]\nCustomKey=preserve\nEnableWebServer=0\n");

        MpchcRegistryConfigurator.GarantirConfigIniPortatil(pastaIni);
        var conteudo = File.ReadAllText(iniPath);
        Assert.Contains("CustomKey=preserve", conteudo);
        Assert.Contains("EnableWebServer=1", conteudo);
        Assert.Contains("WebServerPort=13579", conteudo);
    }

    [Fact]
    public void ConfiguracaoController_RecarregaAdaptadoresADuranteExecucao()
    {
        var projDir = Directory.CreateDirectory(Path.Combine(_tempDir, "proj")).FullName;
        var bib1 = Directory.CreateDirectory(Path.Combine(projDir, "Bib1")).FullName;
        var bib2 = Directory.CreateDirectory(Path.Combine(projDir, "Bib2")).FullName;
        File.WriteAllText(Path.Combine(projDir, ".env"), $"ACE_LIBRARY_DIR={bib1}\nQBITTORRENT_URL=http://127.0.0.1:18080\n");

        var store = new EnvJsonConfigStore(projDir, projDir, new Dictionary<string, string>());
        var cfg = store.Carregar();
        var detector = new DetectorFerramentas(projDir);
        var factory = new AceAdapterFactory(detector, projDir);
        using var repo = new SqliteRepository(Path.Combine(projDir, "ace.db"));
        var meta = factory.CriarMetadata(cfg, factory.CriarCoverCache(cfg));
        var idx = factory.CriarIndexer(cfg);
        var dl1 = factory.CriarDownloader(cfg);
        var pp1 = factory.CriarPostProcessor(cfg);
        var pl1 = factory.CriarPlayer(cfg);
        var fs = new WindowsNtfsFileSystemAdapter();
        var pipeline = new PipelineEpisodiosService(repo, idx, dl1, pp1, fs, bib1);
        var playerMgr = new GerenciadorPlayerService(repo, pl1, fs, bib1, _ => { });
        var catalogo = new CatalogoWatchlistService(repo, meta, fs);
        var otimizador = new OtimizadorBibliotecaService(repo, fs, bib1);
        using var agendador = new AgendadorCiclos(_ => Task.CompletedTask);

        var ctrl = new ConfiguracaoController(store, factory, repo, agendador, detector, pipeline, playerMgr, catalogo, otimizador, dl1, pp1, pl1, () => false, () => [], _ => { }, () => { });
        ctrl.SalvarConfiguracao(cfg with { LibraryDir = bib2, QbUrl = "http://127.0.0.1:18099" });

        Assert.NotSame(dl1, ctrl.DownloaderAtivo);
        Assert.NotSame(pl1, ctrl.PlayerAtivo);
        Assert.Equal(bib2, ctrl.ObterConfiguracaoAtual().LibraryDir);
        (ctrl.DownloaderAtivo as IDisposable)?.Dispose();
        (ctrl.PlayerAtivo as IDisposable)?.Dispose();
        (meta as IDisposable)?.Dispose();
        (idx as IDisposable)?.Dispose();
    }

    [Fact]
    public void OnedirUpdateHelper_GeraScriptComBomUtf8ProtegeDesinstaladorEAbortaSePidPreso()
    {
        var appDir = Directory.CreateDirectory(Path.Combine(_tempDir, "app_inno")).FullName;
        var srcDir = Directory.CreateDirectory(Path.Combine(_tempDir, "src_inno")).FullName;
        var staging = Directory.CreateDirectory(Path.Combine(_tempDir, "staging_inno")).FullName;

        File.WriteAllText(Path.Combine(appDir, "ACE.exe"), "v1");
        File.WriteAllText(Path.Combine(appDir, "unins000.exe"), "unins_exe");
        File.WriteAllText(Path.Combine(appDir, "unins000.dat"), "unins_dat");
        File.WriteAllText(Path.Combine(srcDir, "ACE.exe"), "v2");

        OnedirUpdateHelper.AplicarSubstituicaoDiretaComRollback(appDir, srcDir);
        Assert.True(File.Exists(Path.Combine(appDir, "unins000.exe")));
        Assert.True(File.Exists(Path.Combine(appDir, "unins000.dat")));

        var plano = new PlanoAplicacaoAtualizacao("2.1.0", appDir, staging, srcDir, Path.Combine(staging, "ace.zip"), "abc");
        var ps1Path = OnedirUpdateHelper.GerarScriptSubstituicaoPs1(plano, 9999);
        var bytes = File.ReadAllBytes(ps1Path);
        Assert.True(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF);

        var texto = File.ReadAllText(ps1Path);
        Assert.Contains("unins000.exe", texto, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("unins000.dat", texto, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("if (Get-Process -Id $targetPid", texto, StringComparison.Ordinal);
        Assert.Contains("exit 1", texto, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SidecarToolInstaller_FailClosed_RejeitaSemSha256LimpaStagingEInstalaComDigestValido()
    {
        var mpcZipBytes = CriarZipBinarioFake("mpc-hc64.exe", "mpc-bin-v2");
        var mpcSha = Convert.ToHexStringLower(SHA256.HashData(mpcZipBytes));
        var tdlExeBytes = Encoding.UTF8.GetBytes("tdl-cli-binario-oficial");
        var tdlSha = Convert.ToHexStringLower(SHA256.HashData(tdlExeBytes));
        var incluirDigest = false;

        var handler = new StubHttpMessageHandler((req, _) =>
        {
            var url = req.RequestUri!.ToString();
            if (url.Contains("mpc-hc", StringComparison.OrdinalIgnoreCase) && url.EndsWith("releases/latest", StringComparison.Ordinal))
            {
                var digestProp = incluirDigest ? $", \"digest\": \"sha256:{mpcSha}\"" : string.Empty;
                var json = $$"""
                {
                  "tag_name": "2.3.9",
                  "html_url": "https://github.com/clsid2/mpc-hc/releases/tag/2.3.9",
                  "body": "MPC-HC",
                  "assets": [
                    {"name": "MPC-HC.2.3.9.x64.zip", "browser_download_url": "https://github.com/clsid2/mpc-hc/releases/download/2.3.9/MPC-HC.2.3.9.x64.zip"{{digestProp}}}
                  ]
                }
                """;
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
            }
            if (url.Contains("Tradutor", StringComparison.OrdinalIgnoreCase) && url.EndsWith("releases/latest", StringComparison.Ordinal))
            {
                var digestProp = incluirDigest ? $", \"digest\": \"sha256:{tdlSha}\"" : string.Empty;
                var json = $$"""
                {
                  "tag_name": "v1.5.0",
                  "html_url": "https://github.com/CaioRosa96/TradutorDeLegendas/releases/tag/v1.5.0",
                  "body": "TDL",
                  "assets": [
                    {"name": "tdl-cli.exe", "browser_download_url": "https://github.com/CaioRosa96/TradutorDeLegendas/releases/download/v1.5.0/tdl-cli.exe"{{digestProp}}}
                  ]
                }
                """;
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
            }
            if (url.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(mpcZipBytes) };
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(tdlExeBytes) };
        });

        var projRoot = Directory.CreateDirectory(Path.Combine(_tempDir, "sidecar_fc")).FullName;
        using var http = new HttpClient(handler);
        using var github = new GithubReleaseAdapter(http);
        var detector = new DetectorFerramentas(projRoot, envGetter: _ => null);
        var installer = new SidecarToolInstaller(detector, github, new WingetCliAdapter());

        // 1) Sem digest nem SHA256SUMS.txt -> deve rejeitar fail-closed e não deixar resíduos .staging / .part
        await Assert.ThrowsAsync<InvalidOperationException>(() => installer.BaixarMpchcPortatilAsync());
        await Assert.ThrowsAsync<InvalidOperationException>(() => installer.BaixarTradutorAsync());

        var pastaMpc = detector.PastaPortatil(DetectorFerramentas.PastaMpchc);
        var pastaTrad = detector.PastaPortatil(DetectorFerramentas.PastaTradutor);
        Assert.False(File.Exists(Path.Combine(pastaMpc, "mpc-hc64.exe")));
        Assert.False(File.Exists(Path.Combine(pastaTrad, "TradutorLegendas.exe")));
        if (Directory.Exists(pastaTrad))
        {
            Assert.Empty(Directory.GetFileSystemEntries(pastaTrad));
        }

        // 2) Com digest "sha256:<64-hex>" válido -> instala ambos com sucesso
        incluirDigest = true;
        var mpcInstalado = await installer.BaixarMpchcPortatilAsync();
        var tdlInstalado = await installer.BaixarTradutorAsync();
        Assert.True(File.Exists(mpcInstalado));
        Assert.True(File.Exists(tdlInstalado));
    }

    [Fact]
    public async Task AceAdapterFactory_RecarregarSeConcreto_NaoDescartaHttpClientSincronamenteAntesDoSwap()
    {
        var handler = new StubHttpMessageHandler((req, _) =>
        {
            var path = req.RequestUri!.AbsolutePath;
            var body = path.EndsWith("/auth/login", StringComparison.Ordinal) ? "Ok." : "v5.0.0";
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8) };
        });
        using var httpProprio = new HttpClient(handler);
        var dlAntigo = new QBittorrentWebUiAdapter("http://127.0.0.1:18080", "ace", "123", "ace", httpClient: httpProprio);
        var ppAntigo = new TdlCliSidecarAdapter("tdl.exe", null, _tempDir, null);
        var plAntigo = new MpcHcWindowsAdapter("mpc-hc64.exe");
        var factory = new AceAdapterFactory(new DetectorFerramentas(_tempDir), _tempDir);
        var cfg = new ConfiguracaoSistema { QbUrl = "http://127.0.0.1:18081" };

        var (novoDl, _, novoPl) = factory.RecarregarSeConcreto(cfg, dlAntigo, ppAntigo, plAntigo);
        try
        {
            Assert.NotNull(novoDl);
            Assert.NotNull(novoPl);
            var diag = await dlAntigo.DiagnosticarConexaoAsync();
            Assert.True(diag.Ok);
        }
        finally
        {
            dlAntigo.Dispose();
            plAntigo.Dispose();
            (novoDl as IDisposable)?.Dispose();
            (novoPl as IDisposable)?.Dispose();
        }
    }

    [Fact]
    public async Task OnedirUpdateHelper_ExecutaSwapEmDiretorioComColchetesEApostrofoUnicodeEPreservaPastaCustomizada()
    {
        var nomeEspecial = "App [Portatil] D\u2019Angelo";
        var appDir = Directory.CreateDirectory(Path.Combine(_tempDir, nomeEspecial)).FullName;
        var staging = Directory.CreateDirectory(Path.Combine(_tempDir, $"stg_{nomeEspecial}")).FullName;
        var srcDir = Directory.CreateDirectory(Path.Combine(staging, "extraido")).FullName;

        var customLib = Directory.CreateDirectory(Path.Combine(appDir, "MinhaBibliotecaCustom")).FullName;
        var customEp = Path.Combine(customLib, "ep01.mkv");
        var customDb = Path.Combine(appDir, "meu_acervo.db");
        var dllObsoleta = Path.Combine(appDir, "Velha.dll");

        await File.WriteAllTextAsync(Path.Combine(appDir, "ACE.exe"), "v1");
        await File.WriteAllTextAsync(dllObsoleta, "remover");
        await File.WriteAllTextAsync(customEp, "video_usuario_intacto");
        await File.WriteAllTextAsync(customDb, "sqlite_custom_intacto");

        await File.WriteAllTextAsync(Path.Combine(srcDir, "ACE.exe"), "v2");
        await File.WriteAllTextAsync(Path.Combine(srcDir, "Nova.dll"), "dll_v2");

        var caminhosExtras = new[] { customLib, customDb };
        var plano = new PlanoAplicacaoAtualizacao(
            "2.1.0", appDir, staging, srcDir, Path.Combine(staging, "ace.zip"), "abc", caminhosExtras);
        var ps1Path = OnedirUpdateHelper.GerarScriptSubstituicaoPs1(plano, 0);
        var script = await File.ReadAllTextAsync(ps1Path);

        // O script deve ser estático via param(...), sem interpolar o caminho literal dentro do código PS1, e usar -LiteralPath.
        Assert.DoesNotContain(nomeEspecial, script, StringComparison.Ordinal);
        Assert.Contains("param(", script, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("-LiteralPath", script, StringComparison.OrdinalIgnoreCase);

        if (OperatingSystem.IsWindows())
        {
            var psi = OnedirUpdateHelper.CriarStartInfoScriptSubstituicao(ps1Path, plano, 0, noRelaunch: true);
            psi.RedirectStandardError = true;
            using var proc = global::System.Diagnostics.Process.Start(psi)!;
            var stderr = await proc.StandardError.ReadToEndAsync();
            await proc.WaitForExitAsync();

            Assert.True(proc.ExitCode == 0, $"PowerShell swap falhou ({proc.ExitCode}): {stderr}");
            Assert.Equal("v2", await File.ReadAllTextAsync(Path.Combine(appDir, "ACE.exe")));
            Assert.True(File.Exists(Path.Combine(appDir, "Nova.dll")));
            Assert.False(File.Exists(dllObsoleta));
            Assert.Equal("video_usuario_intacto", await File.ReadAllTextAsync(customEp));
            Assert.Equal("sqlite_custom_intacto", await File.ReadAllTextAsync(customDb));
        }
    }

    private static byte[] CriarZipBinarioFake(string nomeArquivo, string conteudo)
    {
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            var e = archive.CreateEntry(nomeArquivo);
            using var w = new StreamWriter(e.Open());
            w.Write(conteudo);
        }
        return ms.ToArray();
    }

    private static byte[] CriarZipPacoteAceValido()
    {
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            var e = archive.CreateEntry("ACE/ACE.exe");
            using var w = new StreamWriter(e.Open());
            w.Write("exe-binary-stub");
        }
        return ms.ToArray();
    }
}
