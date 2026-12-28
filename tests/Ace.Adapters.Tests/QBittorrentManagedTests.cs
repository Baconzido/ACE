using Ace.Adapters.System;

namespace Ace.Adapters.Tests;

public sealed class QBittorrentManagedTests : IDisposable
{
    private readonly string _tempDir;

    public QBittorrentManagedTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"ace_qb_mgr_test_{Guid.NewGuid():N}");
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
    public void Pbkdf2_GeraEValidaFormatoQtByteArray()
    {
        var senha = QBittorrentPbkdf2.GerarSenhaWebUi();
        var hash = QBittorrentPbkdf2.GerarHashPbkdf2(senha);

        Assert.StartsWith("@ByteArray(", hash);
        Assert.EndsWith(")", hash);
        Assert.True(QBittorrentPbkdf2.ValidarHashPbkdf2(senha, hash));
        Assert.True(QBittorrentPbkdf2.ValidarHashPbkdf2(senha, $"\"{hash}\""));
        Assert.False(QBittorrentPbkdf2.ValidarHashPbkdf2("senha-errada", hash));
    }

    [Fact]
    public void IniManager_AtualizaIdempotentementePreservandoSecoesEChavesDesconhecidas()
    {
        var profileDir = Path.Combine(_tempDir, "qb_profile");
        var iniPath = QBittorrentIniManager.ObterCaminhoIniPerfil(profileDir);
        Directory.CreateDirectory(Path.GetDirectoryName(iniPath)!);

        File.WriteAllText(iniPath, "[Preferences]\nCustomKey=preserve-me\nWebUI\\Port=8080\n");
        var hash = QBittorrentPbkdf2.GerarHashPbkdf2("segredo123");

        QBittorrentIniManager.GarantirConfiguracaoIni(profileDir, 18082, "ace", hash, portaBt: 51234);
        var linhas = QBittorrentIniManager.LerLinhasIniQt(iniPath);

        Assert.Equal("true", QBittorrentIniManager.LerValorChaveIni(linhas, "LegalNotice", "Accepted"));
        Assert.Equal("18082", QBittorrentIniManager.LerValorChaveIni(linhas, "Preferences", @"WebUI\Port"));
        Assert.Equal("preserve-me", QBittorrentIniManager.LerValorChaveIni(linhas, "Preferences", "CustomKey"));
        Assert.Equal($"\"{hash}\"", QBittorrentIniManager.LerValorChaveIni(linhas, "Preferences", @"WebUI\Password_PBKDF2"));
        Assert.Equal("51234", QBittorrentIniManager.LerValorChaveIni(linhas, "BitTorrent", @"Session\Port"));
    }

    [Fact]
    public void ProcessManager_SelecionaPortaLivrePreparaCredenciaisELancaPerfilIsolado()
    {
        var binQb = Path.Combine(_tempDir, "bin", "qbittorrent", "qbittorrent.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(binQb)!);
        File.WriteAllBytes(binQb, []);

        var detector = new DetectorFerramentas(_tempDir, envGetter: _ => null);
        IReadOnlyList<string>? cmdCapturado = null;
        var tentativasOnline = 0;

        var mgr = new QBittorrentProcessManager(
            detector,
            processStarter: cmd =>
            {
                cmdCapturado = cmd;
                return null;
            },
            verificadorPorta: porta => porta != 18080,
            sleeper: _ => { });

        var profileDir = Path.Combine(_tempDir, "perfil");
        var prep = mgr.GarantirPerfilECredenciais(profileDir, "http://127.0.0.1:18080", "ace", "");
        Assert.Equal(18081, prep.Porta);
        Assert.Equal("http://127.0.0.1:18081", prep.Url);
        Assert.True(prep.AlterouCredenciais);
        Assert.True(File.Exists(prep.IniPath));

        var (sucesso, _) = mgr.GarantirEmExecucao(
            string.Empty,
            profileDir,
            prep.Url,
            () => Interlocked.Increment(ref tentativasOnline) >= 2);

        Assert.True(sucesso);
        Assert.NotNull(cmdCapturado);
        Assert.Contains(cmdCapturado!, arg => arg.StartsWith("--profile=", StringComparison.Ordinal));

        var iniTexto = File.ReadAllText(prep.IniPath);
        Assert.Contains("CheckForUpdates=false", iniTexto, StringComparison.Ordinal);
        Assert.Contains(@"General\StartMinimized=true", iniTexto, StringComparison.Ordinal);
        Assert.Contains(@"General\NoSplashScreen=true", iniTexto, StringComparison.Ordinal);
        Assert.Contains(@"General\CloseToTray=true", iniTexto, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GarantirPerfilECredenciais_ComSocketQbGerenciadoAtivoNaPorta_PreservaPortaSemReescreverIni()
    {
        var profileDir = Path.Combine(_tempDir, "perfil_ativo");
        const string usuario = "ace";
        const string senha = "senha_segura_perfil_gerenciado";

        using var listener = AbrirListenerNaFaixaPadraoOuEfemera(out var portaAtiva);
        using var cts = new CancellationTokenSource();
        var servidorFakeTask = SimularWebUiQbGerenciadoAsync(listener, usuario, senha, cts.Token);

        try
        {
            var hash = QBittorrentPbkdf2.GerarHashPbkdf2(senha);
            QBittorrentIniManager.GarantirConfiguracaoIni(profileDir, portaAtiva, usuario, hash);
            var urlConfigurada = $"http://127.0.0.1:{portaAtiva}";

            var detector = new DetectorFerramentas(_tempDir, envGetter: _ => null);
            var mgr = new QBittorrentProcessManager(detector, sleeper: _ => { });

            var prep = mgr.GarantirPerfilECredenciais(profileDir, urlConfigurada, usuario, senha);

            Assert.Equal(portaAtiva, prep.Porta);
            Assert.Equal(urlConfigurada, prep.Url);
            Assert.False(prep.AlterouCredenciais);

            var linhas = QBittorrentIniManager.LerLinhasIniQt(prep.IniPath);
            Assert.Equal(
                portaAtiva.ToString(global::System.Globalization.CultureInfo.InvariantCulture),
                QBittorrentIniManager.LerValorChaveIni(linhas, "Preferences", @"WebUI\Port"));
        }
        finally
        {
            await cts.CancelAsync();
            listener.Stop();
            try { await servidorFakeTask; } catch { }
        }
    }

    [Fact]
    public void GarantirPerfilECredenciais_ComPortaOcupadaQueNaoResponde_PreservaPortaEIni()
    {
        // Aceita a conexão e nunca responde, como um qBittorrent ocupado além do tempo limite da sonda.
        using var listener = AbrirListenerNaFaixaPadraoOuEfemera(out var porta);
        var (profileDir, iniPath) = CriarPerfilComIni("perfil_lento", porta);
        var iniAntes = File.ReadAllText(iniPath);

        var prep = new QBittorrentProcessManager(new DetectorFerramentas(_tempDir, envGetter: _ => null))
            .GarantirPerfilECredenciais(profileDir, $"http://127.0.0.1:{porta}", "ace", SenhaPerfil);

        Assert.Equal(porta, prep.Porta);
        Assert.False(prep.AlterouCredenciais);
        Assert.Equal(iniAntes, File.ReadAllText(iniPath));
    }

    [Theory]
    [InlineData("200 OK", "Fails.")]
    [InlineData("404 Not Found", "nada aqui")]
    public async Task GarantirPerfilECredenciais_ComOutroServicoRespondendoNaPorta_TrocaDePorta(string status, string corpo)
    {
        using var listener = new global::System.Net.Sockets.TcpListener(global::System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var porta = ((global::System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        var servidor = ResponderUmaVezAsync(listener, status, corpo);
        var (profileDir, _) = CriarPerfilComIni("perfil_alheio", porta);

        var prep = new QBittorrentProcessManager(
                new DetectorFerramentas(_tempDir, envGetter: _ => null),
                verificadorPorta: p => p != porta)
            .GarantirPerfilECredenciais(profileDir, $"http://127.0.0.1:{porta}", "ace", SenhaPerfil);
        await servidor;

        Assert.Equal(QBittorrentProcessManager.PortaWebUiPadrao, prep.Porta);
        Assert.True(prep.AlterouCredenciais);
    }

    private const string SenhaPerfil = "senha_segura_perfil_gerenciado";

    private (string ProfileDir, string IniPath) CriarPerfilComIni(string nome, int porta)
    {
        var profileDir = Path.Combine(_tempDir, nome);
        var ini = QBittorrentIniManager.GarantirConfiguracaoIni(
            profileDir, porta, "ace", QBittorrentPbkdf2.GerarHashPbkdf2(SenhaPerfil));
        return (profileDir, ini);
    }

    private static async Task ResponderUmaVezAsync(
        global::System.Net.Sockets.TcpListener listener,
        string status,
        string corpo)
    {
        using var client = await listener.AcceptTcpClientAsync();
        await using var stream = client.GetStream();
        var buffer = new byte[8192];
        var texto = string.Empty;
        while (!texto.Contains("password=", StringComparison.Ordinal))
        {
            var lidos = await stream.ReadAsync(buffer);
            if (lidos == 0) { return; }
            texto += global::System.Text.Encoding.UTF8.GetString(buffer, 0, lidos);
        }
        await stream.WriteAsync(global::System.Text.Encoding.UTF8.GetBytes(
            $"HTTP/1.1 {status}\r\nContent-Length: {corpo.Length}\r\nConnection: close\r\n\r\n{corpo}"));
    }

    private static global::System.Net.Sockets.TcpListener AbrirListenerNaFaixaPadraoOuEfemera(out int porta)
    {
        for (var p = QBittorrentProcessManager.PortaWebUiPadrao; p <= QBittorrentProcessManager.PortaWebUiMax; p++)
        {
            try
            {
                var l = new global::System.Net.Sockets.TcpListener(global::System.Net.IPAddress.Loopback, p);
                l.Start();
                porta = p;
                return l;
            }
            catch
            {
                // Tenta próxima porta caso 18080 já esteja em uso real na máquina de dev.
            }
        }

        var fallback = new global::System.Net.Sockets.TcpListener(global::System.Net.IPAddress.Loopback, 0);
        fallback.Start();
        porta = ((global::System.Net.IPEndPoint)fallback.LocalEndpoint).Port;
        return fallback;
    }

    private static async Task SimularWebUiQbGerenciadoAsync(
        global::System.Net.Sockets.TcpListener listener,
        string usuarioEsperado,
        string senhaEsperada,
        CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            global::System.Net.Sockets.TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(ct);
            }
            catch
            {
                break;
            }

            using (client)
            await using (var stream = client.GetStream())
            {
                var buffer = new byte[8192];
                var totalLidos = 0;
                var reqTexto = string.Empty;
                while (totalLidos < buffer.Length)
                {
                    var lidos = await stream.ReadAsync(buffer.AsMemory(totalLidos), ct);
                    if (lidos == 0)
                    {
                        break;
                    }
                    totalLidos += lidos;
                    reqTexto = global::System.Text.Encoding.UTF8.GetString(buffer, 0, totalLidos);
                    var sepIdx = reqTexto.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                    if (sepIdx >= 0 && reqTexto.Contains("username=", StringComparison.Ordinal))
                    {
                        break;
                    }
                }
                var autenticado = reqTexto.Contains($"username={Uri.EscapeDataString(usuarioEsperado)}", StringComparison.Ordinal)
                    && reqTexto.Contains($"password={Uri.EscapeDataString(senhaEsperada)}", StringComparison.Ordinal);
                var corpo = autenticado ? "Ok." : "Fails.";
                var resp = $"HTTP/1.1 200 OK\r\nServer: qBittorrent\r\nContent-Type: text/plain\r\nContent-Length: {corpo.Length}\r\nConnection: close\r\n\r\n{corpo}";
                var respBytes = global::System.Text.Encoding.ASCII.GetBytes(resp);
                await stream.WriteAsync(respBytes, ct);
                await stream.FlushAsync(ct);
            }
        }
    }
}
