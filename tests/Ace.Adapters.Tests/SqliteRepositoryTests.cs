using Ace.Adapters.Persistence;
using Ace.Domain;
using Microsoft.Data.Sqlite;

namespace Ace.Adapters.Tests;

public sealed class SqliteRepositoryTests : IDisposable
{
    private readonly string _tempDir;

    public SqliteRepositoryTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"ace_repo_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public void GoldenFixtureV19_CarregaObrasAliasesEEpisodiosSemPerdas()
    {
        var fixtureOrigem = Path.Combine(AppContext.BaseDirectory, "ace_v1_9_fixture.db");
        Assert.True(File.Exists(fixtureOrigem), $"Fixture ausente em {fixtureOrigem}");

        var copiaDb = Path.Combine(_tempDir, "fixture_copia.db");
        File.Copy(fixtureOrigem, copiaDb, overwrite: true);

        using var repo = new SqliteRepository(copiaDb);
        Assert.Equal(2, repo.ObterVersaoSchema());
        Assert.Equal("wal", repo.ObterJournalMode(), ignoreCase: true);

        var obras = repo.ListarObras();
        Assert.Equal(3, obras.Count);

        var frieren = repo.ObterObra(101);
        Assert.NotNull(frieren);
        Assert.Equal("Sousou no Frieren", frieren!.CanonicalTitle);
        Assert.Equal("x265", frieren.Profile.Codec);
        Assert.True(frieren.Profile.PreferirBatch);

        var aliases = repo.ObterAliases(101);
        Assert.Contains("Frieren S1", aliases);
        Assert.Contains("Frieren: Beyond Journey's End", aliases);

        var agrupados = repo.ListarEpisodiosAgrupados();
        Assert.Equal(3, agrupados[101].Count);
        Assert.Equal(2, agrupados[202].Count);
        Assert.Equal(2, agrupados[303].Count);

        var epRecap = repo.ObterEpisodioPorNumero(202, 4.5);
        Assert.NotNull(epRecap);
        Assert.Equal("202:ep4.5", epRecap!.EpisodeId);
        Assert.Equal(EpisodeStatus.NaJanelaDeBusca, epRecap.Status);

        var epEmAndamento = repo.ObterEpisodio("101:ep02");
        Assert.NotNull(epEmAndamento);
        Assert.Equal(EpisodeStatus.EmAndamento, epEmAndamento!.Status);
        Assert.Equal(600_000, epEmAndamento.PlaybackPositionMs);
        Assert.Equal("TDL", epEmAndamento.FonteLegenda);

        // Atualiza reprodução atomicamente acima do limiar de 85%
        Assert.True(repo.AtualizarReproducao("101:ep02", 1_300_000, 1_440_000));
        var atualizado = repo.ObterEpisodio("101:ep02")!;
        Assert.True(atualizado.IsWatched);
        Assert.Equal(EpisodeStatus.Assistido, atualizado.Status);
    }

    [Fact]
    public void CrudCompleto_EmBancoNovo_PersisteObrasAliasesEEpisodios()
    {
        var dbPath = Path.Combine(_tempDir, "ace.db");
        using var repo = new SqliteRepository(dbPath);

        repo.SalvarObra(
            501,
            "Dandadan",
            new SearchProfile(modoDownload: ModoDownload.OnDemand, onDemandJanela: 3));

        var ep = new TrackedEpisode(
            TrackedEpisode.GerarId(501, 1),
            501,
            1.0,
            "2024-10-03T15:00:00Z",
            EpisodeStatus.ProntoParaAssistir,
            ProcessedFilePath: @"D:\Biblioteca\Dandadan\01.mkv");
        repo.SalvarEpisodio(ep);

        Assert.Single(repo.ListarEpisodios(501, EpisodeStatus.ProntoParaAssistir));
        Assert.True(repo.LimparArquivoProcessado(ep.EpisodeId, limparRaw: true));
        Assert.Null(repo.ObterEpisodio(ep.EpisodeId)!.ProcessedFilePath);

        Assert.True(repo.RemoverObra(501));
        Assert.Null(repo.ObterObra(501));
        Assert.Empty(repo.ListarEpisodios(501));
    }

    [Fact]
    public void MigracaoV1ParaV2_PreservaDadosDaGoldenFixtureEAdicionaNovasColunas()
    {
        var fixtureOrigem = Path.Combine(AppContext.BaseDirectory, "ace_v1_9_fixture.db");
        var copiaDb = Path.Combine(_tempDir, "migracao_v1_v2.db");
        File.Copy(fixtureOrigem, copiaDb, overwrite: true);

        using var repo = new SqliteRepository(copiaDb);
        Assert.Equal(2, repo.ObterVersaoSchema());
        Assert.Equal(3, repo.ListarObras().Count);
        Assert.Equal(7, repo.ListarEpisodios().Count);

        var colunas = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var conn = new SqliteConnection($"Data Source={copiaDb}"))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "PRAGMA table_info(tracked_episodes);";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                colunas.Add(reader.GetString(1));
            }
        }

        Assert.Contains("substituicao_torrent_hash", colunas);
        Assert.Contains("last_attempt_at_utc", colunas);

        var epMigrado = repo.ObterEpisodio("101:ep02")!;
        var epComNovosCampos = epMigrado.ComSubstituicaoPt(true, "hash_pt_v2") with
        {
            LastAttemptAtUtc = "2026-12-27T14:00:00Z",
        };
        repo.SalvarEpisodio(epComNovosCampos);

        var recarregado = repo.ObterEpisodio("101:ep02")!;
        Assert.True(recarregado.EmSubstituicao);
        Assert.Equal("hash_pt_v2", recarregado.SubstituicaoTorrentHash);
        Assert.Equal("2026-12-27T14:00:00Z", recarregado.LastAttemptAtUtc);
    }

    [Fact]
    public void SalvarEpisodio_ComTorrentHashERawFilePathNulos_DeveLimparColunasNoSqlite()
    {
        var dbPath = Path.Combine(_tempDir, "limpeza_nulos.db");
        using var repo = new SqliteRepository(dbPath);

        repo.SalvarObra(
            777,
            "Dungeon Meshi",
            new SearchProfile(customAliases: ["Delicious in Dungeon"]),
            coverLocalPath: @"D:\Capas\777.jpg");

        var ep = new TrackedEpisode(
            TrackedEpisode.GerarId(777, 1),
            777,
            1.0,
            "2024-01-04T15:00:00Z",
            EpisodeStatus.ProntoParaAssistir,
            TorrentHash: "hash_original_777",
            RawFilePath: @"D:\Temp\Dungeon_01.mkv",
            ProcessedFilePath: @"D:\Bib\Dungeon_01.mkv");
        repo.SalvarEpisodio(ep);

        repo.SalvarEpisodio(ep with
        {
            TorrentHash = null,
            RawFilePath = null,
            ProcessedFilePath = null,
        });

        var recarregado = repo.ObterEpisodio(ep.EpisodeId)!;
        Assert.Null(recarregado.TorrentHash);
        Assert.Null(recarregado.RawFilePath);
        Assert.Null(recarregado.ProcessedFilePath);

        repo.SalvarObra(777, "Dungeon Meshi", new SearchProfile(), coverLocalPath: null);
        Assert.Null(repo.ObterObra(777)!.CoverLocalPath);
    }

    [Fact]
    public void UsoAposDispose_DeveLancarObjectDisposedException()
    {
        var dbPath = Path.Combine(_tempDir, "disposed.db");
        var repo = new SqliteRepository(dbPath);
        repo.SalvarObra(10, "Obra Teste", new SearchProfile());
        repo.Dispose();

        // Dispose repetido deve ser idempotente, mas qualquer operação de acesso deve falhar.
        repo.Dispose();
        Assert.Throws<ObjectDisposedException>(() => repo.ListarObras());
        Assert.Throws<ObjectDisposedException>(() => repo.ObterVersaoSchema());
    }
}
