using Ace.Domain;
using Ace.Services.Tests.Fakes;

namespace Ace.Services.Tests;

public sealed class OnDemandAndInicializacaoTests
{
    [Fact]
    public void InicializarEpisodiosObra_OnDemand_NaoEnfileiraFuturosERespeitaJanela()
    {
        var repo = new InMemoryRepositoryFake();
        var agora = new DateTimeOffset(2025, 4, 15, 12, 0, 0, TimeSpan.Zero);
        var profile = new SearchProfile(modoDownload: ModoDownload.OnDemand, onDemandJanela: 3);

        var schedule = new List<AiringScheduleSlot>
        {
            new(1, agora.AddDays(-14).ToUnixTimeSeconds()),
            new(2, agora.AddDays(-7).ToUnixTimeSeconds()),
            new(3, agora.AddHours(-1).ToUnixTimeSeconds()),
            new(4, agora.AddDays(7).ToUnixTimeSeconds()),
        };

        var criados = GerenciadorOnDemandService.InicializarEpisodiosObra(
            101, 12, profile, repo, schedule, "RELEASING", 4, agora.AddDays(7).ToString("O"), agora);

        Assert.Equal(3, criados.Count);
        Assert.Equal(EpisodeStatus.NaJanelaDeBusca, repo.ObterEpisodio("101:ep01")!.Status);
        Assert.Equal(EpisodeStatus.NaJanelaDeBusca, repo.ObterEpisodio("101:ep02")!.Status);
        Assert.Equal(EpisodeStatus.AguardandoExibicao, repo.ObterEpisodio("101:ep04")!.Status);
        Assert.Null(repo.ObterEpisodio("101:ep03"));
    }

    [Fact]
    public async Task VerificarEAvancarJanela_ReutilizaBatchExistenteESincronizaPrioridade()
    {
        var repo = new InMemoryRepositoryFake();
        var dl = new FakeDownloader();
        var batchHash = "1111111111111111111111111111111111111111";

        repo.SalvarObra(101, "Frieren", new SearchProfile(modoDownload: ModoDownload.OnDemand, onDemandJanela: 2));
        repo.SalvarEpisodio(new TrackedEpisode(
            "101:ep01", 101, 1.0, "2024-01-01T00:00:00Z", EpisodeStatus.Assistido,
            TorrentHash: batchHash, IsWatched: true));
        repo.SalvarEpisodio(new TrackedEpisode(
            "101:ep02", 101, 2.0, "2024-01-08T00:00:00Z", EpisodeStatus.Baixando,
            TorrentHash: batchHash));

        dl.Torrents[batchHash] = new TorrentStatus(batchHash, "Frieren Batch", "downloading", 0.3, @"D:\Temp");
        dl.Arquivos[batchHash] =
        [
            new(0, "Frieren - 01.mkv", @"D:\Temp\01.mkv", 400_000_000, 1.0, 1),
            new(1, "Frieren - 02.mkv", @"D:\Temp\02.mkv", 400_000_000, 0.5, 1),
            new(2, "Frieren - 03.mkv", @"D:\Temp\03.mkv", 400_000_000, 0.0, 0),
        ];

        var novos = await GerenciadorOnDemandService.VerificarEAvancarJanelaAsync(
            101, repo, new DateTimeOffset(2024, 2, 1, 0, 0, 0, TimeSpan.Zero), dl);

        Assert.Single(novos);
        Assert.Equal("101:ep03", novos[0].EpisodeId);
        Assert.Equal(EpisodeStatus.Baixando, novos[0].Status);
        Assert.Equal(batchHash, novos[0].TorrentHash);
        Assert.Contains(dl.PrioridadesAplicadas, p => p.Priority == 1 && p.FileIds.Contains(2));
    }

    [Fact]
    public async Task ConcluirEpisodio_OnDemandBatchComAutoDelete_AvancaJanelaAntesDeLimparEMantemTorrentBatchVivo()
    {
        var repo = new InMemoryRepositoryFake();
        var fs = new InMemoryFileSystemFake();
        var dl = new FakeDownloader();
        var player = new FakePlayer();
        const string libDir = @"D:\Biblioteca";
        const string batchHash = "2222222222222222222222222222222222222222";

        var raw2 = @"D:\Biblioteca_temp_downloads\Frieren\Frieren - 02.mkv";
        var proc2 = @"D:\Biblioteca\Frieren\Frieren - 02.mkv";
        fs.AdicionarArquivo(raw2, 500_000_000, inode: "ino_batch_2");
        fs.AdicionarArquivo(proc2, 500_000_000, inode: "ino_batch_2");

        repo.SalvarObra(
            101,
            "Frieren",
            new SearchProfile(modoDownload: ModoDownload.OnDemand, onDemandJanela: 2),
            totalEpisodes: 12);
        repo.SalvarEpisodio(new TrackedEpisode(
            "101:ep01", 101, 1.0, "2024-01-01T00:00:00Z", EpisodeStatus.Assistido,
            TorrentHash: batchHash, IsWatched: true));
        repo.SalvarEpisodio(new TrackedEpisode(
            "101:ep02", 101, 2.0, "2024-01-08T00:00:00Z", EpisodeStatus.ProntoParaAssistir,
            TorrentHash: batchHash, RawFilePath: raw2, ProcessedFilePath: proc2, IsWatched: false));

        dl.Torrents[batchHash] = new TorrentStatus(batchHash, "Frieren Batch 01-12", "uploading", 1.0, @"D:\Biblioteca_temp_downloads\Frieren");
        dl.Arquivos[batchHash] =
        [
            new(0, "Frieren - 01.mkv", @"D:\Biblioteca_temp_downloads\Frieren\Frieren - 01.mkv", 500_000_000, 1.0, 1),
            new(1, "Frieren - 02.mkv", raw2, 500_000_000, 1.0, 1),
            new(2, "Frieren - 03.mkv", @"D:\Biblioteca_temp_downloads\Frieren\Frieren - 03.mkv", 500_000_000, 0.0, 0),
        ];

        var playerMgr = new GerenciadorPlayerService(
            repo, player, fs, libDir, _ => { }, autoDeleteProvider: () => true, downloader: dl);

        var concluido = await playerMgr.ConcluirEpisodioAsync("101:ep02", excluirVideo: true);

        Assert.NotNull(concluido);
        Assert.True(concluido!.IsWatched);
        Assert.False(fs.ArquivoExiste(proc2));
        Assert.Empty(dl.TorrentsRemovidos);
        Assert.True(dl.Torrents.ContainsKey(batchHash));

        var ep03 = repo.ObterEpisodio("101:ep03");
        Assert.NotNull(ep03);
        Assert.Equal(EpisodeStatus.Baixando, ep03!.Status);
        Assert.Equal(batchHash, ep03.TorrentHash);
    }
}
