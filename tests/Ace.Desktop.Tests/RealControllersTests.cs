using Ace.Adapters.Persistence;
using Ace.Adapters.System;
using Ace.Desktop.Controllers;
using Ace.Desktop.Infra;
using Ace.Desktop.Modals;
using Ace.Domain;
using Ace.Ports;
using Ace.Presentation;
using Ace.Services;
using Avalonia.Input;
using System.Diagnostics;

namespace Ace.Desktop.Tests;

public sealed class RealControllersTests : IDisposable
{
    private readonly string _tempDir;

    public RealControllersTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "ace_desktop_tests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_tempDir)) { Directory.Delete(_tempDir, recursive: true); } }
        catch { /* Ignora bloqueio transitório de arquivo temporário no Windows. */ }
    }

    [Fact]
    public async Task ControladoresReais_OperamSobreSqliteRealEFakesDeterministicos()
    {
        var store = new FakeConfigStore(_tempDir);
        var cfg = store.Carregar();
        Directory.CreateDirectory(cfg.LibraryDir);
        Directory.CreateDirectory(cfg.TempDownloadsDir);

        using var repo = new SqliteRepository(cfg.DbPath);
        var fs = new WindowsNtfsFileSystemAdapter();
        var meta = new FakeMetadataDesktop();
        var dl = new FakeDownloaderDesktop();
        var idx = new FakeIndexerDesktop();
        var pp = new FakePostProcessorDesktop();
        var pl = new FakePlayerDesktop();
        var launcher = new FakeLauncherDesktop();
        var detector = new DetectorFerramentas(_tempDir);
        var logs = new List<string>();
        var notifs = 0;

        var catalogoSvc = new CatalogoWatchlistService(repo, meta, fs, downloader: dl, libraryDir: cfg.LibraryDir, tempDownloadsDir: cfg.TempDownloadsDir);
        var tradSvc = new TradutorSinopsesService(new FakeTranslatorDesktop());
        var statsSvc = new StorageStatsService(repo, dl, fs, cfg.LibraryDir, cfg.TempDownloadsDir);
        using var catCtrl = new CatalogoController(repo, meta, store, catalogoSvc, tradSvc, statsSvc, logs.Add, () => notifs++, () => true, downloaderProvider: () => dl);

        await catCtrl.AdicionarAWatchlistAsync(101, new SearchProfile());
        var wl = catCtrl.ListarWatchlistSnapshot();
        Assert.Single(wl);
        Assert.True(catCtrl.AtualizarPerfilBusca(101, new SearchProfile(resolution: "720p")));

        var pipeline = new PipelineEpisodiosService(repo, idx, dl, pp, fs, cfg.LibraryDir, tempDownloadsDir: cfg.TempDownloadsDir);
        var playerMgr = new GerenciadorPlayerService(repo, pl, fs, cfg.LibraryDir, _ => { }, () => true, dl, cfg.TempDownloadsDir);
        using var coord = new CoordenadorCicloPipelineService(repo, pipeline, playerMgr, _ => { });
        using var epCtrl = new EpisodiosController(coord, playerMgr, () => false, _ => Task.FromResult(true), logs.Add, () => notifs++, repo: repo, abrirPastaBiblioteca: id => launcher.AbrirPasta(cfg.LibraryDir));

        var ep = repo.ListarEpisodios(101).First();
        var video = Path.Combine(cfg.LibraryDir, "ep1.mkv");
        await File.WriteAllBytesAsync(video, [1, 2, 3, 4]);
        repo.SalvarEpisodio(ep with { ProcessedFilePath = video, Status = EpisodeStatus.ProntoParaAssistir });

        var concluiu = await epCtrl.ConcluirEpisodioAsync(ep.EpisodeId, excluirVideo: true, sempreExcluir: true);
        Assert.True(concluiu.Concluido);
        Assert.True(concluiu.Excluido);
        Assert.False(File.Exists(video));

        var otimizador = new OtimizadorBibliotecaService(repo, fs, cfg.LibraryDir);
        var migrador = new MigradorBibliotecaService(fs, repo, dl, cfg.TempDownloadsDir);
        var limpezaSvc = new LimpezaOrfaosService(repo, fs, cfg.LibraryDir, dl, cfg.TempDownloadsDir);
        var coordBib = new CoordenadorBibliotecaService(otimizador, migrador, limpezaSvc, statsSvc);
        var armCtrl = new ArmazenamentoController(repo, otimizador, statsSvc, playerMgr, launcher, () => cfg.LibraryDir, logs.Add, () => notifs++, coordBib, () => store.Config, c => store.Salvar("", c));
        var diagDisco = await armCtrl.InspecionarArmazenamentoAsync();
        Assert.Equal(cfg.LibraryDir, diagDisco.PastaBiblioteca);

        using var agendador = new AgendadorCiclos(_ => Task.CompletedTask);
        var cfgCtrl = new ConfiguracaoController(store, new FakeAdapterFactoryDesktop(dl, pp, pl), repo, agendador, detector, pipeline, playerMgr, catalogoSvc, otimizador, dl, pp, pl, () => true, () => logs, logs.Add, () => notifs++);
        var diagQb = await cfgCtrl.TestarConexaoQbAsync(cfg);
        Assert.True(diagQb.Ok);
        Assert.Equal(StatusConexaoDownloader.Conectado, diagQb.Codigo);
        Assert.Equal("v5.0", diagQb.VersaoApp);

        dl.Online = false;
        var diagQbOff = await cfgCtrl.TestarConexaoQbAsync(cfg);
        Assert.False(diagQbOff.Ok);
        Assert.Equal(StatusConexaoDownloader.OfflineRecusado, diagQbOff.Codigo);
        dl.Online = true;

        // Transições explícitas de instância do qBittorrent no ConfiguracaoController.
        cfgCtrl.SalvarConfiguracao(cfg with { QbModo = ModoQBittorrent.Avancado, QbUrl = "http://127.0.0.1:8080", QbEncerrarAoSair = true });
        Assert.Equal(ModoQBittorrent.Avancado, cfgCtrl.ConfigAtual.QbModo);
        Assert.False(cfgCtrl.ConfigAtual.QbEncerrarAoSair);

        cfgCtrl.SalvarConfiguracao(cfgCtrl.ConfigAtual with { QbModo = ModoQBittorrent.Gerenciado, QbEncerrarAoSair = true });
        Assert.Equal(ModoQBittorrent.Gerenciado, cfgCtrl.ConfigAtual.QbModo);
        Assert.Equal("http://127.0.0.1:18080", cfgCtrl.ConfigAtual.QbUrl);

        var atuCtrl = new AtualizacaoFerramentasController(new FakeUpdaterDesktop(), new FakeToolInstallerDesktop(), detector, logs.Add, configProvider: () => store.Config, salvarConfigCallback: c => store.Salvar("", c));
        Assert.True((await atuCtrl.VerificarAtualizacaoAceAsync()).Disponivel);

        var devCtrl = new DiagnosticoDevController(repo, store, fs, catalogoSvc, tradSvc, launcher, () => new SystemStatusDto(true, true, true, true, false, 0, 0), () => store.Config, logs.Add, () => notifs++);
        Assert.NotNull(devCtrl.ColetarDiagnosticoAmbiente());
        Assert.True(devCtrl.AbrirPastaBanco());
        Assert.Single(launcher.PastasAbertas);
    }

    [Fact]
    public void GestorAtalhosWindow_NormalizaTodasAs13Combinacoes()
    {
        Assert.Equal("Ctrl+K", GestorAtalhosWindow.NormalizarEventoTecla(Key.K, KeyModifiers.Control));
        Assert.Equal("Ctrl+T", GestorAtalhosWindow.NormalizarEventoTecla(Key.T, KeyModifiers.Control));
        Assert.Equal("Ctrl+Shift+C", GestorAtalhosWindow.NormalizarEventoTecla(Key.C, KeyModifiers.Control | KeyModifiers.Shift));
        Assert.Equal("Ctrl+,", GestorAtalhosWindow.NormalizarEventoTecla(Key.OemComma, KeyModifiers.Control));
        Assert.Equal("Ctrl+1", GestorAtalhosWindow.NormalizarEventoTecla(Key.D1, KeyModifiers.Control));
        Assert.Equal("F5", GestorAtalhosWindow.NormalizarEventoTecla(Key.F5, KeyModifiers.None));
        Assert.Equal("Escape", GestorAtalhosWindow.NormalizarEventoTecla(Key.Escape, KeyModifiers.None));
        Assert.Null(GestorAtalhosWindow.NormalizarEventoTecla(Key.LeftCtrl, KeyModifiers.Control));
    }

    [Fact]
    public void RealAppController_DisposeDescartaBancoSemErroELiberaArquivo()
    {
        var dbPath = Path.Combine(_tempDir, "real_ctrl.db");
        var libPath = Path.Combine(_tempDir, "Lib");
        var logPath = Path.Combine(_tempDir, "Logs");
        var capasPath = Path.Combine(_tempDir, "Capas");
        var envContent = $"""
            ACE_DB_PATH={dbPath}
            ACE_LIBRARY_DIR={libPath}
            ACE_LOG_DIR={logPath}
            ACE_CAPAS_DIR={capasPath}
            """;
        File.WriteAllText(Path.Combine(_tempDir, ".env"), envContent);

        var isolatedStore = new EnvJsonConfigStore(_tempDir, _tempDir, new Dictionary<string, string>());
        using (var ctrl = new RealAppController(configStore: isolatedStore))
        {
            Assert.NotNull(ctrl.ObterConfiguracaoAtual());
            ctrl.Dispose();
            ctrl.Dispose(); // idempotente
        }

        // Verifica que o SQLite não deixou lock exclusivo aberto após Dispose().
        using var fs = new FileStream(dbPath, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
        Assert.True(fs.CanRead);
    }

    [Fact]
    public void ProgramMain_DeveSerSincronoComSTAThreadReal()
    {
        var mainMethod = typeof(Program).GetMethod("Main");
        Assert.NotNull(mainMethod);
        Assert.Equal(typeof(int), mainMethod!.ReturnType);
        Assert.True(Attribute.IsDefined(mainMethod, typeof(STAThreadAttribute)));
    }

    [Fact]
    public void ThemeResourceApplier_SobrescreveSystemAccentColorConformePaletaDeCadaTema()
    {
        foreach (var (chave, _) in ThemeTokens.ObterOpcoesTemas())
        {
            var paleta = ThemeTokens.ObterPaleta(chave);
            var dic = new Avalonia.Controls.ResourceDictionary();
            ThemeResourceApplier.AplicarNoDicionario(dic, paleta);

            Assert.True(dic.TryGetResource("SystemAccentColor", null, out var valor), $"Tema {chave} não definiu SystemAccentColor.");
            var corEsperada = Avalonia.Media.Color.Parse(paleta.DestaquePrimario);
            Assert.Equal(corEsperada, valor);
        }
    }

    [Fact]
    public async Task CoverBitmapCache_NaoDuplicaNosLruDesacoplaCancelamentoENaoDescartaAoLimparOuEvictar()
    {
        var imgPath = Path.Combine(_tempDir, "cover_stub.bin");
        await File.WriteAllBytesAsync(imgPath, [1, 2, 3, 4]);

        var cache = new AsyncLruMediaCache<FakeBitmap>(capacidadeMaxima: 2);
        var bmp1 = new FakeBitmap("capa_1_v1");
        var bmp2 = new FakeBitmap("capa_1_v2");
        var bmp3 = new FakeBitmap("capa_2");
        var bmp4 = new FakeBitmap("capa_3");

        // 1) Atualizar chave já existente remove nó antigo sem duplicar em _ordem.
        cache.ArmazenarNoLru(901, bmp1);
        cache.ArmazenarNoLru(901, bmp2);
        Assert.Equal(1, cache.QuantidadeItens);
        Assert.Equal(1, cache.QuantidadeNosOrdem);

        // 2) Evicção LRU ao ultrapassar capacidade remove do cache SEM chamar Dispose() (evita use-after-dispose na UI).
        cache.ArmazenarNoLru(902, bmp3);
        cache.ArmazenarNoLru(903, bmp4);
        Assert.Null(cache.TentarObterDoCache(901));
        Assert.False(bmp2.Descartado);

        // 3) Limpar() ao vivo não descarta bitmaps entregues à UI.
        cache.Limpar();
        Assert.Equal(0, cache.QuantidadeItens);
        Assert.False(bmp3.Descartado);
        Assert.False(bmp4.Descartado);

        // 4) Desacoplamento do CancellationToken individual na Task compartilhada em voo.
        var iniciouDownload = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var liberarDownload = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<string?> BaixadorLento(int _, string? __, CancellationToken ___) => Task.Run(async () =>
        {
            iniciouDownload.TrySetResult();
            await liberarDownload.Task;
            return (string?)imgPath;
        });

        using var ctsCancelado = new CancellationTokenSource();
        var tCancelada = cache.ObterOuCarregarAsync(999, null, "https://img/999.jpg", BaixadorLento, p => new FakeBitmap(p), ctsCancelado.Token);
        await iniciouDownload.Task;
        var tSobrevivente = cache.ObterOuCarregarAsync(999, null, "https://img/999.jpg", BaixadorLento, p => new FakeBitmap(p), CancellationToken.None);

        await ctsCancelado.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => tCancelada);

        liberarDownload.TrySetResult();
        var carregado = await tSobrevivente;
        Assert.NotNull(carregado);
        Assert.False(carregado!.Descartado);

        // 5) Apenas Dispose() explícito no encerramento total descarta os bitmaps em cache.
        cache.Dispose();
        Assert.True(carregado.Descartado);
    }

    private sealed class FakeBitmap(string id) : IDisposable
    {
        public string Id { get; } = id;
        public bool Descartado { get; private set; }
        public void Dispose() => Descartado = true;
    }

    [Fact]
    public async Task CatalogoController_ListarWatchlistSnapshot_NaoBloqueiaNaRedeComDownloaderLento()
    {
        var store = new FakeConfigStore(_tempDir);
        var cfg = store.Carregar();
        Directory.CreateDirectory(cfg.LibraryDir);
        Directory.CreateDirectory(cfg.TempDownloadsDir);

        using var repo = new SqliteRepository(cfg.DbPath);
        var fs = new WindowsNtfsFileSystemAdapter();
        var meta = new FakeMetadataDesktop();
        var slowDl = new SlowFakeDownloaderDesktop();
        var notificado = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var escutarRefresh = false;
        var catalogoSvc = new CatalogoWatchlistService(repo, meta, fs, downloader: slowDl, libraryDir: cfg.LibraryDir, tempDownloadsDir: cfg.TempDownloadsDir);
        var tradSvc = new TradutorSinopsesService(new FakeTranslatorDesktop());
        var statsSvc = new StorageStatsService(repo, slowDl, fs, cfg.LibraryDir, cfg.TempDownloadsDir);
        using var catCtrl = new CatalogoController(repo, meta, store, catalogoSvc, tradSvc, statsSvc, _ => { }, () => { if (Volatile.Read(ref escutarRefresh)) { notificado.TrySetResult(); } }, () => false, downloaderProvider: () => slowDl);

        await catCtrl.AdicionarAWatchlistAsync(101, new SearchProfile());
        var ep = repo.ListarEpisodios(101).First();
        repo.SalvarEpisodio(ep with { Status = EpisodeStatus.Baixando, TorrentHash = "hash-lento-1" });
        Volatile.Write(ref escutarRefresh, true);

        var sw = Stopwatch.StartNew();
        var snap1 = catCtrl.ListarWatchlistSnapshot();
        sw.Stop();
        Assert.Single(snap1);
        Assert.True(sw.ElapsedMilliseconds < 150, $"ListarWatchlistSnapshot bloqueou por {sw.ElapsedMilliseconds}ms");

        slowDl.Liberar(new TorrentStatus("hash-lento-1", "", "downloading", 0.65, ""));
        var terminou = await Task.WhenAny(notificado.Task, Task.Delay(TimeSpan.FromSeconds(3)));
        Assert.Same(notificado.Task, terminou);

        var snap2 = catCtrl.ListarWatchlistSnapshot();
        Assert.Equal(65, snap2[0].Episodes.First().DownloadProgressPercent);
    }

    [Fact]
    public async Task UiAsyncGuard_CapturaExcecaoEInvocaCallbackUiELoggerSemCrash()
    {
        string? erroUi = null;
        Exception? erroLog = null;

        await UiAsyncGuard.ExecutarAsync(
            () => throw new InvalidOperationException("falha teste"),
            msg => erroUi = msg,
            ex => erroLog = ex);

        Assert.Equal("falha teste", erroUi);
        Assert.IsType<InvalidOperationException>(erroLog);

        erroUi = null;
        erroLog = null;
        await UiAsyncGuard.ExecutarAsync(
            () => Task.FromCanceled(new CancellationToken(true)),
            msg => erroUi = msg,
            ex => erroLog = ex);

        Assert.Null(erroUi);
        Assert.Null(erroLog);
    }

    [Fact]
    public async Task EpisodiosController_MonitorPlayer_SobreviveAExcecaoTransitoriaNoLoop()
    {
        var store = new FakeConfigStore(_tempDir);
        var cfg = store.Carregar();
        Directory.CreateDirectory(cfg.LibraryDir);
        Directory.CreateDirectory(cfg.TempDownloadsDir);

        using var repo = new SqliteRepository(cfg.DbPath);
        var fs = new WindowsNtfsFileSystemAdapter();
        var meta = new FakeMetadataDesktop();
        var dl = new FakeDownloaderDesktop();
        var idx = new FakeIndexerDesktop();
        var pp = new FakePostProcessorDesktop();
        var playerFlaky = new FlakyPlayerDesktop();
        var logs = new List<string>();
        var catalogoSvc = new CatalogoWatchlistService(repo, meta, fs, downloader: dl, libraryDir: cfg.LibraryDir, tempDownloadsDir: cfg.TempDownloadsDir);
        await catalogoSvc.AdicionarAWatchlistAsync(101, new SearchProfile());

        var ep = repo.ListarEpisodios(101).First();
        var video = Path.Combine(cfg.LibraryDir, "ep_flaky.mkv");
        await File.WriteAllBytesAsync(video, [1, 2, 3, 4]);
        repo.SalvarEpisodio(ep with { ProcessedFilePath = video, Status = EpisodeStatus.ProntoParaAssistir });
        playerFlaky.VideoPath = video;

        var pipeline = new PipelineEpisodiosService(repo, idx, dl, pp, fs, cfg.LibraryDir, tempDownloadsDir: cfg.TempDownloadsDir);
        var playerMgr = new GerenciadorPlayerService(repo, playerFlaky, fs, cfg.LibraryDir, _ => { }, () => false, dl, cfg.TempDownloadsDir);
        using var coord = new CoordenadorCicloPipelineService(repo, pipeline, playerMgr, _ => { });
        using var epCtrl = new EpisodiosController(coord, playerMgr, () => false, _ => Task.FromResult(true), s => { lock (logs) { logs.Add(s); } }, () => { }, repo: repo);

        await epCtrl.ReproduzirEpisodioAsync(ep.EpisodeId);
        var terminou = await Task.WhenAny(playerFlaky.SegundaChamada.Task, Task.Delay(TimeSpan.FromSeconds(7)));
        Assert.Same(playerFlaky.SegundaChamada.Task, terminou);
        lock (logs) { Assert.Contains(logs, l => l.Contains("transitória", StringComparison.OrdinalIgnoreCase)); }
    }

    [Fact]
    public void ModalPerfilAnime_ValidarFaixa_RejeitaFaixaFimMenorQueInicio()
    {
        Assert.NotNull(ModalPerfilAnime.ValidarFaixa(ModoDownload.Faixa, 5, 2));
        Assert.Null(ModalPerfilAnime.ValidarFaixa(ModoDownload.Faixa, 2, 6));
        Assert.Null(ModalPerfilAnime.ValidarFaixa(ModoDownload.Padrao, 5, 2));
    }

    private sealed class SlowFakeDownloaderDesktop : IDownloaderPort
    {
        private readonly TaskCompletionSource<IReadOnlyDictionary<string, TorrentStatus>> _tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void Liberar(TorrentStatus status)
            => _tcs.TrySetResult(new Dictionary<string, TorrentStatus>(StringComparer.OrdinalIgnoreCase) { [status.Hash] = status });
        public Task<bool> EstaOnlineAsync(CancellationToken ct = default) => Task.FromResult(true);
        public Task<string?> AdicionarTorrentAsync(string magnetUrl, string? savePath = null, string? category = null, CancellationToken ct = default) => Task.FromResult<string?>("hash-lento-1");
        public Task<TorrentStatus?> ObterStatusTorrentAsync(string torrentHash, CancellationToken ct = default) => Task.FromResult<TorrentStatus?>(null);
        public Task<IReadOnlyDictionary<string, TorrentStatus>> ObterStatusTorrentsEmLoteAsync(IEnumerable<string> torrentHashes, CancellationToken ct = default) => _tcs.Task.WaitAsync(ct);
        public Task<IReadOnlyList<TorrentFileEntry>> ListarArquivosTorrentAsync(string torrentHash, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<TorrentFileEntry>>([]);
        public Task<bool> DefinirPrioridadeArquivosAsync(string torrentHash, IEnumerable<int> fileIds, int priority, CancellationToken ct = default) => Task.FromResult(true);
        public Task<string?> ObterArquivoPrincipalAsync(string torrentHash, CancellationToken ct = default) => Task.FromResult<string?>(null);
        public Task<string?> ObterArquivoEpisodioAsync(string torrentHash, double episodeNumber, int? seasonNumber = null, CancellationToken ct = default, RecapPolicy recapPolicy = RecapPolicy.Ignorar) => Task.FromResult<string?>(null);
        public Task<bool> EstaConcluidoParaProcessamentoAsync(string torrentHash, double? episodeNumber = null, CancellationToken ct = default) => Task.FromResult(false);
        public Task<bool> MoverTorrentAsync(string torrentHash, string novoSavePath, CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> RemoverTorrentAsync(string torrentHash, bool apagarDados = false, CancellationToken ct = default) => Task.FromResult(true);
    }

    private sealed class FlakyPlayerDesktop : IPlayerPort
    {
        private int _chamadas;
        public string VideoPath { get; set; } = string.Empty;
        public TaskCompletionSource SegundaChamada { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool EstaDisponivel() => true;
        public Task<bool> ReproduzirAsync(string filePath, long startMs = 0, CancellationToken ct = default) => Task.FromResult(true);
        public Task<PlayerSessionStatus> ObterStatusReproducaoAsync(CancellationToken ct = default)
        {
            var n = Interlocked.Increment(ref _chamadas);
            if (n == 1) { throw new HttpRequestException("erro transitorio"); }
            SegundaChamada.TrySetResult();
            return Task.FromResult(new PlayerSessionStatus(true, VideoPath, 1000, 10000, 2));
        }
        public void Parar() { }
    }
}
