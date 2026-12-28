using Ace.Domain;
using Ace.Services.Tests.Fakes;

namespace Ace.Services.Tests;

public sealed class PipelineAndCoordenadorTests
{
    [Fact]
    public async Task CicloCompleto_PromoverBuscarProcessarEReproduzir_EmiteEventosEAvancaJanela()
    {
        var repo = new InMemoryRepositoryFake();
        var fs = new InMemoryFileSystemFake();
        var indexer = new FakeIndexer();
        var dl = new FakeDownloader();
        var post = new FakePostProcessor(fs) { SkipAsOriginalPt = true };
        var player = new FakePlayer();
        var eventos = new List<AppEvent>();

        var libDir = @"D:\Biblioteca";
        var agora = new DateTimeOffset(2025, 4, 15, 15, 0, 0, TimeSpan.Zero);

        repo.SalvarObra(101, "Dandadan", new SearchProfile(preferredGroups: ["SubsPlease"], resolution: "1080p"));
        repo.SalvarEpisodio(new TrackedEpisode(
            "101:ep01", 101, 1.0, agora.AddHours(-2).ToString("O"), EpisodeStatus.AguardandoExibicao));

        var hash = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
        indexer.UltimosLancamentos.Add(
            ReleaseParser.ParseRelease("[SubsPlease] Dandadan - 01 (1080p) [PT-BR]", $"magnet:?xt=urn:btih:{hash}", hash)!);

        var pipeline = new PipelineEpisodiosService(repo, indexer, dl, post, fs, libDir);
        var playerMgr = new GerenciadorPlayerService(repo, player, fs, libDir, e => eventos.Add(e), downloader: dl);
        using var coord = new CoordenadorCicloPipelineService(repo, pipeline, playerMgr, e => eventos.Add(e));

        // Ciclo 1: promove ep01 -> busca -> inicia download
        var resumo1 = await coord.ExecutarCicloSchedulerAsync(agora);
        Assert.Equal(1, resumo1["promovidos"]);
        Assert.Equal(1, resumo1["buscados"]);
        Assert.Equal(EpisodeStatus.Baixando, repo.ObterEpisodio("101:ep01")!.Status);

        // Simula conclusão do torrent em seed
        var rawFile = @"D:\Biblioteca_temp_downloads\Dandadan\Dandadan - 01.mkv";
        fs.AdicionarArquivo(rawFile, 900_000_000);
        dl.Torrents[hash] = new TorrentStatus(hash, "Dandadan - 01", "uploading", 1.0, @"D:\Biblioteca_temp_downloads\Dandadan");
        dl.Arquivos[hash] = [new(0, "Dandadan - 01.mkv", rawFile, 900_000_000, 1.0, 1)];

        // Ciclo 2: detecta seed -> hardlink ORIGINAL_PT na biblioteca -> PRONTO_PARA_ASSISTIR
        var resumo2 = await coord.ExecutarCicloSchedulerAsync(agora);
        Assert.Equal(1, resumo2["processados"]);
        var epPronto = repo.ObterEpisodio("101:ep01")!;
        Assert.Equal(EpisodeStatus.ProntoParaAssistir, epPronto.Status);
        Assert.Equal("ORIGINAL_PT", epPronto.FonteLegenda);
        Assert.True(fs.ArquivoExiste(epPronto.ProcessedFilePath!));

        // Reproduz e atinge >= 85% -> ASSISTIDO
        Assert.True(await playerMgr.ReproduzirEpisodioAsync("101:ep01"));
        player.Session = new PlayerSessionStatus(true, epPronto.ProcessedFilePath, 900_000, 1_000_000, 2);
        var monitorado = await playerMgr.MonitorarSessaoPlayerAtivaAsync();
        Assert.NotNull(monitorado);
        Assert.True(monitorado!.IsWatched);
        Assert.Equal(EpisodeStatus.Assistido, monitorado.Status);
        Assert.Contains(eventos, e => e is CicloConcluido);
    }

    [Fact]
    public async Task TradutorSinopsesService_DeduplicaChamadasConcorrentes()
    {
        var translator = new FakeSynopsisTranslator();
        var svc = new TradutorSinopsesService(translator);

        var t1 = svc.TraduzirSinopseAsync(777, "Original synopsis");
        var t2 = svc.TraduzirSinopseAsync(777, "Original synopsis");
        var resultados = await Task.WhenAll(t1, t2);

        Assert.Equal("Sinopse traduzida.", resultados[0]);
        Assert.Equal("Sinopse traduzida.", resultados[1]);
        Assert.Equal(1, translator.Chamadas);
        Assert.Equal("Sinopse traduzida.", svc.ObterTraducaoCache(777, "Original synopsis"));
    }

    [Fact]
    public async Task AgendadorCiclos_ExecutaComPeriodicTimerECancelaSemExcecoes()
    {
        var execucoes = 0;
        var atingiuDois = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var agendador = new AgendadorCiclos(_ =>
        {
            if (Interlocked.Increment(ref execucoes) >= 2)
            {
                atingiuDois.TrySetResult();
            }
            return Task.CompletedTask;
        });

        agendador.Iniciar(TimeSpan.FromMilliseconds(25), TimeSpan.Zero);
        var concluido = await Task.WhenAny(atingiuDois.Task, Task.Delay(TimeSpan.FromSeconds(5)));
        await agendador.PararAsync();

        Assert.Same(atingiuDois.Task, concluido);
        Assert.False(agendador.Ativo);
    }

    [Fact]
    public async Task ProcessarJanelaDeBusca_AplicaBackoffProgressivoESobrevive48HorasSemMartelarNyaa()
    {
        var repo = new InMemoryRepositoryFake();
        var fs = new InMemoryFileSystemFake();
        var indexer = new FakeIndexer();
        var dl = new FakeDownloader();
        var post = new FakePostProcessor(fs);

        var t0 = new DateTimeOffset(2026, 4, 1, 12, 30, 0, TimeSpan.Zero);
        var airing = t0.AddMinutes(-30);

        repo.SalvarObra(201, "Frieren", new SearchProfile(preferredGroups: ["SubsPlease"], resolution: "1080p"));
        repo.SalvarEpisodio(new TrackedEpisode(
            "201:ep01", 201, 1.0, airing.ToString("O"), EpisodeStatus.NaJanelaDeBusca));

        var pipeline = new PipelineEpisodiosService(repo, indexer, dl, post, fs, @"D:\Biblioteca");

        // t = +0m: primeira busca é executada
        await pipeline.ProcessarJanelaDeBuscaAsync(t0);
        var rssApos0 = indexer.ChamadasUltimosLancamentos;
        var buscaApos0 = indexer.ChamadasBuscaPorTermo;
        Assert.Equal(1, rssApos0);
        Assert.True(buscaApos0 > 0);
        var ep = repo.ObterEpisodio("201:ep01")!;
        Assert.Equal(EpisodeStatus.NaJanelaDeBusca, ep.Status);
        Assert.Equal(1, ep.RetryCount);
        Assert.False(string.IsNullOrWhiteSpace(ep.LastAttemptAtUtc));

        // t = +1m: bloqueado pelo backoff de 5m -> NENHUMA consulta ao Nyaa
        await pipeline.ProcessarJanelaDeBuscaAsync(t0.AddMinutes(1));
        Assert.Equal(rssApos0, indexer.ChamadasUltimosLancamentos);
        Assert.Equal(buscaApos0, indexer.ChamadasBuscaPorTermo);

        // t = +5m, +10m, +15m: avança retries 2, 3, 4 (degrau de 5m)
        await pipeline.ProcessarJanelaDeBuscaAsync(t0.AddMinutes(5));
        Assert.Equal(2, repo.ObterEpisodio("201:ep01")!.RetryCount);
        await pipeline.ProcessarJanelaDeBuscaAsync(t0.AddMinutes(10));
        Assert.Equal(3, repo.ObterEpisodio("201:ep01")!.RetryCount);
        await pipeline.ProcessarJanelaDeBuscaAsync(t0.AddMinutes(15));
        Assert.Equal(4, repo.ObterEpisodio("201:ep01")!.RetryCount);

        // t = +20m (apenas +5m após retry 4): bloqueado pelo degrau de 15m!
        var buscasAntes20m = indexer.ChamadasBuscaPorTermo;
        await pipeline.ProcessarJanelaDeBuscaAsync(t0.AddMinutes(20));
        Assert.Equal(buscasAntes20m, indexer.ChamadasBuscaPorTermo);
        Assert.Equal(4, repo.ObterEpisodio("201:ep01")!.RetryCount);

        // t = +30m, +45m, +60m, +75m: avança retries 5, 6, 7, 8 (degrau de 15m)
        await pipeline.ProcessarJanelaDeBuscaAsync(t0.AddMinutes(30));
        await pipeline.ProcessarJanelaDeBuscaAsync(t0.AddMinutes(45));
        await pipeline.ProcessarJanelaDeBuscaAsync(t0.AddMinutes(60));
        await pipeline.ProcessarJanelaDeBuscaAsync(t0.AddMinutes(75));
        Assert.Equal(8, repo.ObterEpisodio("201:ep01")!.RetryCount);

        // t = +105m (+30m após retry 8): bloqueado pelo degrau de 60m!
        var buscasAntes105m = indexer.ChamadasBuscaPorTermo;
        await pipeline.ProcessarJanelaDeBuscaAsync(t0.AddMinutes(105));
        Assert.Equal(buscasAntes105m, indexer.ChamadasBuscaPorTermo);

        // t = +2h (+135m -> +60m após +75m) até +24h e +47h: mesmo passando de 12 tentativas, sobrevive até 48h!
        for (var hora = 3; hora <= 24; hora++)
        {
            await pipeline.ProcessarJanelaDeBuscaAsync(t0.AddHours(hora));
        }
        var ep24h = repo.ObterEpisodio("201:ep01")!;
        Assert.True(ep24h.RetryCount >= 12);
        Assert.Equal(EpisodeStatus.NaJanelaDeBusca, ep24h.Status);

        await pipeline.ProcessarJanelaDeBuscaAsync(t0.AddHours(47));
        Assert.Equal(EpisodeStatus.NaJanelaDeBusca, repo.ObterEpisodio("201:ep01")!.Status);

        // t = +48h: janela de 48h esgotada -> transiciona para AtrasadoOuErro
        await pipeline.ProcessarJanelaDeBuscaAsync(t0.AddHours(48));
        Assert.Equal(EpisodeStatus.AtrasadoOuErro, repo.ObterEpisodio("201:ep01")!.Status);
    }

    [Fact]
    public async Task BuscarEpisodioManual_IgnoraEsperaDeBackoff()
    {
        var repo = new InMemoryRepositoryFake();
        var fs = new InMemoryFileSystemFake();
        var indexer = new FakeIndexer();
        var dl = new FakeDownloader();
        var post = new FakePostProcessor(fs);
        var player = new FakePlayer();
        var t0 = DateTimeOffset.UtcNow.AddMinutes(-1);

        repo.SalvarObra(202, "Dandadan", new SearchProfile(preferredGroups: ["SubsPlease"], resolution: "1080p"));
        repo.SalvarEpisodio(new TrackedEpisode(
            "202:ep01", 202, 1.0, t0.AddHours(-2).ToString("O"),
            EpisodeStatus.NaJanelaDeBusca, RetryCount: 2, LastAttemptAtUtc: t0.ToString("O")));

        var hash = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
        indexer.PorTermo["Dandadan"] =
        [
            ReleaseParser.ParseRelease("[SubsPlease] Dandadan - 01 (1080p)", $"magnet:?xt=urn:btih:{hash}", hash)!,
        ];

        var pipeline = new PipelineEpisodiosService(repo, indexer, dl, post, fs, @"D:\Biblioteca");
        var playerMgr = new GerenciadorPlayerService(repo, player, fs, @"D:\Biblioteca", _ => { }, downloader: dl);
        using var coord = new CoordenadorCicloPipelineService(repo, pipeline, playerMgr, _ => { });

        var resultado = await coord.BuscarEpisodioManualAsync("202:ep01");
        Assert.NotNull(resultado);
        Assert.Equal(EpisodeStatus.Baixando, resultado!.Status);
        Assert.Equal(hash, resultado.TorrentHash);
    }

    [Fact]
    public async Task ProcessarDownloadsELegendas_CuraEpisodioZumbiEmTraduzindoLegendaSemRawOuComBackupLegendaErrada()
    {
        var repo = new InMemoryRepositoryFake();
        var fs = new InMemoryFileSystemFake();
        var indexer = new FakeIndexer();
        var dl = new FakeDownloader();
        var post = new FakePostProcessor(fs);
        const string libDir = @"D:\Biblioteca";

        repo.SalvarObra(301, "Frieren", new SearchProfile());

        // Cenário 1 (Caso C): crash durante retradução -> RawFilePath ausente, ProcessedFilePath sumiu, mas existe *_legenda_errada.mkv
        var procOriginal = Path.Combine(libDir, "Frieren", "Frieren - 01.mkv");
        var backupErrada = Path.Combine(libDir, "Frieren", "Frieren - 01_legenda_errada.mkv");
        fs.AdicionarArquivo(backupErrada, 650_000_000, hashConteudo: "video_original_salvo");
        repo.SalvarEpisodio(new TrackedEpisode(
            "301:ep01", 301, 1.0, "2026-01-01T12:00:00Z",
            EpisodeStatus.TraduzindoLegenda,
            RawFilePath: @"D:\Temp\inexistente.mkv",
            ProcessedFilePath: procOriginal,
            FonteLegenda: "TDL"));

        // Cenário 2 (Caso D): crash sem RawFilePath, sem torrent e sem backup -> deve transicionar para AtrasadoOuErro
        repo.SalvarEpisodio(new TrackedEpisode(
            "301:ep02", 301, 2.0, "2026-01-08T12:00:00Z",
            EpisodeStatus.TraduzindoLegenda,
            RawFilePath: null,
            ProcessedFilePath: null));

        // Cenário 3 (Caso B): RawFilePath sumiu, mas TorrentHash resolve arquivo válido no downloader
        var rawRecuperado = @"D:\Temp\Frieren - 03.mkv";
        fs.AdicionarArquivo(rawRecuperado, 700_000_000);
        dl.Torrents["hash_ep03"] = new TorrentStatus("hash_ep03", "Frieren 03", "uploading", 1.0, @"D:\Temp");
        dl.Arquivos["hash_ep03"] = [new(0, "Frieren - 03.mkv", rawRecuperado, 700_000_000, 1.0, 1)];
        repo.SalvarEpisodio(new TrackedEpisode(
            "301:ep03", 301, 3.0, "2026-01-15T12:00:00Z",
            EpisodeStatus.TraduzindoLegenda,
            TorrentHash: "hash_ep03",
            RawFilePath: @"D:\Temp\caminho_velho.mkv"));

        var pipeline = new PipelineEpisodiosService(repo, indexer, dl, post, fs, libDir);
        await pipeline.ProcessarDownloadsELegendasAsync();

        // Caso C: vídeo restaurado no caminho original e episódio saiu de TraduzindoLegenda
        var ep1 = repo.ObterEpisodio("301:ep01")!;
        Assert.Equal(EpisodeStatus.ProntoParaAssistir, ep1.Status);
        Assert.Equal(procOriginal, ep1.ProcessedFilePath);
        Assert.True(fs.ArquivoExiste(procOriginal));
        Assert.Equal("video_original_salvo", fs.CalcularSha256Arquivo(procOriginal));
        Assert.False(fs.ArquivoExiste(backupErrada));

        // Caso D: erro claro em vez de zumbi eterno
        var ep2 = repo.ObterEpisodio("301:ep02")!;
        Assert.Equal(EpisodeStatus.AtrasadoOuErro, ep2.Status);
        Assert.False(string.IsNullOrWhiteSpace(ep2.ErrorMessage));

        // Caso B: recuperou RawFilePath via torrent e concluiu tradução
        var ep3 = repo.ObterEpisodio("301:ep03")!;
        Assert.Equal(EpisodeStatus.ProntoParaAssistir, ep3.Status);
        Assert.Equal(rawRecuperado, ep3.RawFilePath);
        Assert.True(fs.ArquivoExiste(ep3.ProcessedFilePath!));
    }

    [Fact]
    public void ResetarErroEpisodio_TambemDestravaEpisodioPresoEmTraduzindoLegenda()
    {
        var repo = new InMemoryRepositoryFake();
        var fs = new InMemoryFileSystemFake();
        var indexer = new FakeIndexer();
        var dl = new FakeDownloader();
        var post = new FakePostProcessor(fs);
        var agora = new DateTimeOffset(2026, 4, 10, 15, 0, 0, TimeSpan.Zero);

        repo.SalvarObra(302, "Dandadan", new SearchProfile());
        var ep = new TrackedEpisode(
            "302:ep01", 302, 1.0, agora.AddHours(-2).ToString("O"),
            EpisodeStatus.TraduzindoLegenda, RetryCount: 2, ErrorMessage: "Travado",
            LastAttemptAtUtc: agora.AddMinutes(-1).ToString("O"));
        repo.SalvarEpisodio(ep);

        var pipeline = new PipelineEpisodiosService(repo, indexer, dl, post, fs, @"D:\Biblioteca");
        var resetado = pipeline.ResetarErroEpisodio(ep, agora);

        Assert.Equal(EpisodeStatus.NaJanelaDeBusca, resetado.Status);
        Assert.Equal(0, resetado.RetryCount);
        Assert.Null(resetado.ErrorMessage);
        Assert.Null(resetado.LastAttemptAtUtc);
    }

    [Fact]
    public async Task ProcessarDownloadsELegendas_AplicaBackoff5m15mELimiteDeTresTentativasNaTraducao()
    {
        var repo = new InMemoryRepositoryFake();
        var fs = new InMemoryFileSystemFake();
        var indexer = new FakeIndexer();
        var dl = new FakeDownloader();
        var post = new FakePostProcessor(fs) { FalharTemporariamente = true };
        var t0 = new DateTimeOffset(2026, 4, 20, 18, 0, 0, TimeSpan.Zero);

        const string rawFile = @"D:\Temp\Dandadan - 01.mkv";
        fs.AdicionarArquivo(rawFile, 500_000_000);
        repo.SalvarObra(303, "Dandadan", new SearchProfile());
        repo.SalvarEpisodio(new TrackedEpisode(
            "303:ep01", 303, 1.0, t0.AddHours(-2).ToString("O"),
            EpisodeStatus.TraduzindoLegenda, RawFilePath: rawFile));

        var pipeline = new PipelineEpisodiosService(repo, indexer, dl, post, fs, @"D:\Biblioteca");

        // Tentativa 1 em t0 -> falha temporária -> RetryCount=1, continua TraduzindoLegenda
        await pipeline.ProcessarDownloadsELegendasAsync(t0);
        Assert.Equal(1, post.Chamadas);
        Assert.Equal(EpisodeStatus.TraduzindoLegenda, repo.ObterEpisodio("303:ep01")!.Status);
        Assert.Equal(1, repo.ObterEpisodio("303:ep01")!.RetryCount);

        // t0 + 1m -> bloqueado pelo backoff de 5m -> NÃO chama tradutor
        await pipeline.ProcessarDownloadsELegendasAsync(t0.AddMinutes(1));
        Assert.Equal(1, post.Chamadas);

        // t0 + 5m -> tentativa 2 -> RetryCount=2
        await pipeline.ProcessarDownloadsELegendasAsync(t0.AddMinutes(5));
        Assert.Equal(2, post.Chamadas);
        Assert.Equal(EpisodeStatus.TraduzindoLegenda, repo.ObterEpisodio("303:ep01")!.Status);

        // t0 + 15m (apenas +10m após tentativa 2) -> bloqueado pelo backoff de 15m
        await pipeline.ProcessarDownloadsELegendasAsync(t0.AddMinutes(15));
        Assert.Equal(2, post.Chamadas);

        // t0 + 20m (+15m após tentativa 2) -> tentativa 3 -> esgota limite de 3 -> AtrasadoOuErro
        await pipeline.ProcessarDownloadsELegendasAsync(t0.AddMinutes(20));
        Assert.Equal(3, post.Chamadas);
        Assert.Equal(EpisodeStatus.AtrasadoOuErro, repo.ObterEpisodio("303:ep01")!.Status);
    }

    [Fact]
    public async Task AuditoriaBiblioteca_RestauraBackupLegendaErradaSeCrashOcorreuAntesDeGravarTraduzindo()
    {
        var repo = new InMemoryRepositoryFake();
        var fs = new InMemoryFileSystemFake();
        var indexer = new FakeIndexer();
        var dl = new FakeDownloader();
        var post = new FakePostProcessor(fs);
        const string libDir = @"D:\Biblioteca";

        var procOriginal = Path.Combine(libDir, "Frieren", "Frieren - 05.mkv");
        var backupErrada = Path.Combine(libDir, "Frieren", "Frieren - 05_legenda_errada.mkv");
        fs.AdicionarArquivo(backupErrada, 610_000_000, hashConteudo: "backup_integro");

        repo.SalvarObra(304, "Frieren", new SearchProfile());
        repo.SalvarEpisodio(new TrackedEpisode(
            "304:ep05", 304, 5.0, "2026-01-01T12:00:00Z",
            EpisodeStatus.ProntoParaAssistir, ProcessedFilePath: procOriginal, FonteLegenda: "TDL"));

        var pipeline = new PipelineEpisodiosService(repo, indexer, dl, post, fs, libDir);
        await pipeline.ProcessarDownloadsELegendasAsync();

        var ep = repo.ObterEpisodio("304:ep05")!;
        Assert.Equal(EpisodeStatus.ProntoParaAssistir, ep.Status);
        Assert.Equal(procOriginal, ep.ProcessedFilePath);
        Assert.True(fs.ArquivoExiste(procOriginal));
        Assert.False(fs.ArquivoExiste(backupErrada));
        Assert.Equal("backup_integro", fs.CalcularSha256Arquivo(procOriginal));
    }

    [Fact]
    public async Task ConcorrenciaCicloEPlayer_IsWatchedMarcadoDuranteTraducaoLenta_NaoSofreLostUpdate()
    {
        var repo = new InMemoryRepositoryFake();
        var fs = new InMemoryFileSystemFake();
        var indexer = new FakeIndexer();
        var dl = new FakeDownloader();
        var player = new FakePlayer();
        const string libDir = @"D:\Biblioteca";
        const string rawFile = @"D:\Biblioteca_temp_downloads\Frieren\Frieren - 01.mkv";
        fs.AdicionarArquivo(rawFile, 700_000_000);

        repo.SalvarObra(401, "Frieren", new SearchProfile());
        repo.SalvarEpisodio(new TrackedEpisode(
            "401:ep01", 401, 1.0, "2026-01-01T12:00:00Z",
            EpisodeStatus.TraduzindoLegenda, RawFilePath: rawFile));

        var traducaoIniciada = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var liberarTraducao = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var post = new CallbackPostProcessor(async req =>
        {
            traducaoIniciada.TrySetResult();
            await liberarTraducao.Task;
            var outPath = Path.Combine(req.OutputDir, Path.GetFileName(req.InputMkvPath));
            fs.AdicionarArquivo(outPath, 700_000_000);
            return new PostProcessResult(true, 0, false, false, outPath);
        });

        var pipeline = new PipelineEpisodiosService(repo, indexer, dl, post, fs, libDir);
        var playerMgr = new GerenciadorPlayerService(repo, player, fs, libDir, _ => { }, downloader: dl);

        var tarefaCiclo = pipeline.ProcessarDownloadsELegendasAsync();
        await traducaoIniciada.Task;

        // Usuário avança reprodução e marca como assistido enquanto a tradução lenta ocorre.
        repo.AtualizarReproducao("401:ep01", 920_000, 1_000_000, isWatched: true);
        await playerMgr.AlternarEpisodioAssistidoAsync("401:ep01", watched: true);

        liberarTraducao.TrySetResult();
        await tarefaCiclo;

        var epFinal = repo.ObterEpisodio("401:ep01")!;
        Assert.True(epFinal.IsWatched);
        Assert.Equal(EpisodeStatus.Assistido, epFinal.Status);
        Assert.Equal(920_000, epFinal.PlaybackPositionMs);
        Assert.False(string.IsNullOrWhiteSpace(epFinal.ProcessedFilePath));
    }

    [Fact]
    public async Task Pipeline_EpisodioRemovidoDaWatchlistDuranteTraducao_AbortaGravacaoOrfa()
    {
        var repo = new InMemoryRepositoryFake();
        var fs = new InMemoryFileSystemFake();
        var indexer = new FakeIndexer();
        var dl = new FakeDownloader();
        const string libDir = @"D:\Biblioteca";
        const string rawFile = @"D:\Biblioteca_temp_downloads\Frieren\Frieren - 02.mkv";
        fs.AdicionarArquivo(rawFile, 700_000_000);

        repo.SalvarObra(402, "Frieren", new SearchProfile());
        repo.SalvarEpisodio(new TrackedEpisode(
            "402:ep02", 402, 2.0, "2026-01-01T12:00:00Z",
            EpisodeStatus.TraduzindoLegenda, RawFilePath: rawFile));

        var post = new CallbackPostProcessor(req =>
        {
            // Obra removida da Watchlist no meio do I/O do pós-processador.
            repo.RemoverObra(402);
            var outPath = Path.Combine(req.OutputDir, Path.GetFileName(req.InputMkvPath));
            fs.AdicionarArquivo(outPath, 700_000_000);
            return Task.FromResult(new PostProcessResult(true, 0, false, false, outPath));
        });

        var pipeline = new PipelineEpisodiosService(repo, indexer, dl, post, fs, libDir);
        await pipeline.ProcessarDownloadsELegendasAsync();

        Assert.Null(repo.ObterEpisodio("402:ep02"));
    }

    [Fact]
    public async Task CoordenadorCicloPipeline_DisposeComSemaforoExterno_NaoDescartaSemaforoCompartilhado()
    {
        var repo = new InMemoryRepositoryFake();
        var fs = new InMemoryFileSystemFake();
        var pipeline = new PipelineEpisodiosService(
            repo, new FakeIndexer(), new FakeDownloader(), new FakePostProcessor(fs), fs, @"D:\Biblioteca");
        var playerMgr = new GerenciadorPlayerService(repo, new FakePlayer(), fs, @"D:\Biblioteca", _ => { });
        using var lockCompartilhado = new SemaphoreSlim(1, 1);

        var coord = new CoordenadorCicloPipelineService(repo, pipeline, playerMgr, _ => { }, cicloLock: lockCompartilhado);
        coord.Dispose();

        Assert.True(await lockCompartilhado.WaitAsync(0));
        lockCompartilhado.Release();
    }

    [Fact]
    public async Task MonitorarSessaoPlayerAtiva_ChamadasSimultaneas_ExecutaAutoDeleteApenasUmaVez()
    {
        var repo = new InMemoryRepositoryFake();
        var fs = new InMemoryFileSystemFake();
        const string libDir = @"D:\Biblioteca";
        const string procPath = @"D:\Biblioteca\Dandadan\Dandadan - 01.mkv";
        fs.AdicionarArquivo(procPath, 500_000_000);

        repo.SalvarObra(403, "Dandadan", new SearchProfile());
        repo.SalvarEpisodio(new TrackedEpisode(
            "403:ep01", 403, 1.0, "2026-01-01T12:00:00Z",
            EpisodeStatus.EmAndamento, ProcessedFilePath: procPath));

        var playerLento = new SlowClosingPlayer(procPath);
        var eventos = new List<AppEvent>();
        var playerMgr = new GerenciadorPlayerService(
            repo, playerLento, fs, libDir,
            evt => { lock (eventos) { eventos.Add(evt); } },
            autoDeleteProvider: () => true);

        Assert.True(await playerMgr.ReproduzirEpisodioAsync("403:ep01"));
        playerLento.SimularEncerramentoAos90PorCento();

        var resultados = await Task.WhenAll(
            playerMgr.MonitorarSessaoPlayerAtivaAsync(),
            playerMgr.MonitorarSessaoPlayerAtivaAsync());

        Assert.Equal(1, resultados.Count(r => r is not null));
        var logsExclusao = eventos.OfType<LogEmitido>()
            .Count(l => l.Mensagem.Contains("Arquivo de vídeo excluído", StringComparison.Ordinal));
        Assert.Equal(1, logsExclusao);
    }

    [Fact]
    public async Task AgendadorCiclos_InvocaAoErroCicloQuandoDelegateLancaExcecaoEContinuaAtivo()
    {
        var capturada = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
        var sucessorExecutou = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var tentativas = 0;

        await using var agendador = new AgendadorCiclos(
            _ =>
            {
                var n = Interlocked.Increment(ref tentativas);
                if (n == 1)
                {
                    throw new InvalidOperationException("Falha simulada no ciclo.");
                }
                sucessorExecutou.TrySetResult();
                return Task.CompletedTask;
            },
            aoErroCiclo: ex => capturada.TrySetResult(ex));

        agendador.Iniciar(TimeSpan.FromMilliseconds(20), TimeSpan.Zero);
        var erroConcluido = await Task.WhenAny(capturada.Task, Task.Delay(TimeSpan.FromSeconds(5)));
        var cicloSeguinte = await Task.WhenAny(sucessorExecutou.Task, Task.Delay(TimeSpan.FromSeconds(5)));
        await agendador.PararAsync();

        Assert.Same(capturada.Task, erroConcluido);
        Assert.Same(sucessorExecutou.Task, cicloSeguinte);
        Assert.IsType<InvalidOperationException>(await capturada.Task);
        Assert.Equal("Falha simulada no ciclo.", (await capturada.Task).Message);
    }

    private sealed class CallbackPostProcessor(
        Func<PostProcessRequest, Task<PostProcessResult>> callback) : Ace.Ports.IPostProcessorPort
    {
        public bool EstaDisponivel() => true;
        public Task<PostProcessResult> ProcessarEpisodioAsync(PostProcessRequest req, CancellationToken ct = default) =>
            callback(req);
    }

    private sealed class SlowClosingPlayer(string filePath) : Ace.Ports.IPlayerPort
    {
        private PlayerSessionStatus _status = new(true, filePath, 0, 1_000_000, 2);
        public bool EstaDisponivel() => true;

        public Task<bool> ReproduzirAsync(string path, long startMs = 0, CancellationToken ct = default)
        {
            _status = new PlayerSessionStatus(true, path, startMs, 1_000_000, 2);
            return Task.FromResult(true);
        }

        public void SimularEncerramentoAos90PorCento() =>
            _status = new PlayerSessionStatus(false, filePath, 900_000, 1_000_000, 0);

        public async Task<PlayerSessionStatus> ObterStatusReproducaoAsync(CancellationToken ct = default)
        {
            await Task.Delay(40, ct);
            return _status;
        }

        public void Parar() => _status = _status with { IsRunning = false, State = 0 };
    }
}
