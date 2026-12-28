using Ace.Domain;
using Ace.Services.Tests.Fakes;

namespace Ace.Services.Tests;

public sealed class StorageAndOptimizerTests
{
    [Fact]
    public void OtimizadorBiblioteca_ConverteCopiasIdenticasEmHardlinkEIgnoraDiferentes()
    {
        var repo = new InMemoryRepositoryFake();
        var fs = new InMemoryFileSystemFake();
        var libDir = @"D:\Biblioteca";

        var raw1 = @"D:\Biblioteca_temp_downloads\Frieren\01.mkv";
        var proc1 = @"D:\Biblioteca\Frieren\01.mkv";
        fs.AdicionarArquivo(raw1, 800_000_000, hashConteudo: "sha_igual", inode: "ino_raw_1");
        fs.AdicionarArquivo(proc1, 800_000_000, hashConteudo: "sha_igual", inode: "ino_copia_1");

        var raw2 = @"D:\Biblioteca_temp_downloads\Frieren\02.mkv";
        var proc2 = @"D:\Biblioteca\Frieren\02.mkv";
        fs.AdicionarArquivo(raw2, 800_000_000, hashConteudo: "sha_raw_2", inode: "ino_raw_2");
        fs.AdicionarArquivo(proc2, 800_000_000, hashConteudo: "sha_remux_tdl", inode: "ino_proc_2");

        repo.SalvarObra(101, "Frieren", new SearchProfile());
        repo.SalvarEpisodio(new TrackedEpisode(
            "101:ep01", 101, 1.0, "2024-01-01T00:00:00Z", EpisodeStatus.ProntoParaAssistir,
            RawFilePath: raw1, ProcessedFilePath: proc1));
        repo.SalvarEpisodio(new TrackedEpisode(
            "101:ep02", 101, 2.0, "2024-01-08T00:00:00Z", EpisodeStatus.ProntoParaAssistir,
            RawFilePath: raw2, ProcessedFilePath: proc2));

        var otimizador = new OtimizadorBibliotecaService(repo, fs, libDir);
        var res = otimizador.DeduplicarHardlinks();

        Assert.Equal(2, res.ArquivosVerificados);
        Assert.Equal(1, res.HardlinksCriados);
        Assert.Equal(800_000_000, res.BytesEconomizados);
        Assert.Equal(1, res.IgnoradosDiferentes);
        Assert.True(fs.ArquivosCompartilhamInode(raw1, proc1));
    }

    [Fact]
    public async Task StorageStatsService_DeduplicaPorInodeELimpaAssistidosProtegendoBatch()
    {
        var repo = new InMemoryRepositoryFake();
        var fs = new InMemoryFileSystemFake();
        var dl = new FakeDownloader();
        var libDir = @"D:\Biblioteca";
        var hashBatch = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";

        var proc1 = @"D:\Biblioteca\Dungeon Meshi\01.mkv";
        var proc2 = @"D:\Biblioteca\Dungeon Meshi\02.mkv";
        var raw1 = @"D:\Biblioteca_temp_downloads\Dungeon Meshi\01.mkv";
        fs.AdicionarArquivo(raw1, 500_000_000, inode: "ino_shared");
        fs.AdicionarArquivo(proc1, 500_000_000, inode: "ino_shared");
        fs.AdicionarArquivo(proc2, 600_000_000, inode: "ino_ep2");

        repo.SalvarObra(202, "Dungeon Meshi", new SearchProfile());
        repo.SalvarEpisodio(new TrackedEpisode(
            "202:ep01", 202, 1.0, "2024-01-01T00:00:00Z", EpisodeStatus.Assistido,
            TorrentHash: hashBatch, RawFilePath: raw1, ProcessedFilePath: proc1, IsWatched: true));
        repo.SalvarEpisodio(new TrackedEpisode(
            "202:ep02", 202, 2.0, "2024-01-08T00:00:00Z", EpisodeStatus.ProntoParaAssistir,
            TorrentHash: hashBatch, ProcessedFilePath: proc2, IsWatched: false));

        dl.Torrents[hashBatch] = new TorrentStatus(hashBatch, "Batch", "uploading", 1.0);

        var stats = new StorageStatsService(repo, dl, fs, libDir);
        var snap = stats.CalcularEspacoObras(repo.ListarEpisodiosAgrupados());

        Assert.Equal(1_100_000_000, snap.BytesPorObra[202]);
        Assert.Equal(500_000_000, snap.BytesAssistidosPorObra[202]);

        var limpeza = await stats.LimparAssistidosObraAsync(202);
        Assert.Equal(1, limpeza.ArquivosRemovidos);
        Assert.Equal(500_000_000, limpeza.BytesLiberados);
        Assert.False(fs.ArquivoExiste(proc1));
        Assert.True(fs.ArquivoExiste(raw1)); // Torrent compartilhado com ep02 não foi removido!
        Assert.Empty(dl.TorrentsRemovidos);
    }

    [Fact]
    public async Task LimparAssistidosObra_QuandoExclusaoFisicaFalha_PreservaProcessedFilePathNoRepositorio()
    {
        var repo = new InMemoryRepositoryFake();
        var fsInterno = new InMemoryFileSystemFake();
        var dl = new FakeDownloader();
        const string libDir = @"D:\Biblioteca";
        const string procTravado = @"D:\Biblioteca\Frieren\Frieren - 01.mkv";
        fsInterno.AdicionarArquivo(procTravado, 450_000_000);

        var fsComLock = new LockedFileSystemDecorator(fsInterno, procTravado);
        repo.SalvarObra(303, "Frieren", new SearchProfile());
        repo.SalvarEpisodio(new TrackedEpisode(
            "303:ep01", 303, 1.0, "2024-01-01T00:00:00Z", EpisodeStatus.Assistido,
            ProcessedFilePath: procTravado, IsWatched: true));

        var stats = new StorageStatsService(repo, dl, fsComLock, libDir);
        var resultado = await stats.LimparAssistidosObraAsync(303);

        Assert.Equal(0, resultado.ArquivosRemovidos);
        Assert.True(fsInterno.ArquivoExiste(procTravado));
        Assert.Equal(procTravado, repo.ObterEpisodio("303:ep01")!.ProcessedFilePath);
    }

    [Fact]
    public async Task LimpezaOrfaos_RemoveTorrentZumbiEmTempDownloadsSemReferenciaEmTrackedEpisodes()
    {
        var repo = new InMemoryRepositoryFake();
        var fs = new InMemoryFileSystemFake();
        var dl = new FakeDownloaderComDiagnostico();
        const string libDir = @"D:\Biblioteca";
        const string tempDir = @"D:\TempAce";

        repo.SalvarObra(404, "Dandadan", new SearchProfile());
        repo.SalvarEpisodio(new TrackedEpisode(
            "404:ep01", 404, 1.0, "2026-01-01T12:00:00Z", EpisodeStatus.Baixando,
            TorrentHash: "hash_novo_ativo"));

        dl.Torrents["hash_novo_ativo"] = new TorrentStatus("hash_novo_ativo", "Dandadan 01 Novo", "downloading", 0.5, Path.Combine(tempDir, "Dandadan"));
        dl.Torrents["hash_zumbi_troca_manual"] = new TorrentStatus("hash_zumbi_troca_manual", "Dandadan 01 Antigo", "stalledUP", 1.0, Path.Combine(tempDir, "Dandadan"));
        dl.Torrents["hash_pessoal_usuario"] = new TorrentStatus("hash_pessoal_usuario", "Ubuntu ISO", "uploading", 1.0, @"D:\MeusDownloadsPessoais");

        var limpeza = new LimpezaOrfaosService(repo, fs, libDir, dl, tempDir);
        var diag = await limpeza.InspecionarDiscoAsync();
        Assert.Equal(1, diag.QtdTorrentsOrfaos);

        var res = await limpeza.LimparSobrasAsync(removerTorrentsOrfaos: true);
        Assert.Equal(1, res.TorrentsRemovidos);
        Assert.Contains("hash_zumbi_troca_manual", dl.TorrentsRemovidos);
        Assert.DoesNotContain("hash_novo_ativo", dl.TorrentsRemovidos);
        Assert.DoesNotContain("hash_pessoal_usuario", dl.TorrentsRemovidos);
    }

    private sealed class LockedFileSystemDecorator(Ace.Ports.IFileSystemPort inner, string lockedPath) : Ace.Ports.IFileSystemPort
    {
        public bool ArquivoExiste(string caminho) => inner.ArquivoExiste(caminho);
        public bool DiretorioExiste(string caminho) => inner.DiretorioExiste(caminho);
        public void GarantirDiretorio(string caminho) => inner.GarantirDiretorio(caminho);
        public long ObterTamanhoArquivo(string caminho) => inner.ObterTamanhoArquivo(caminho);
        public long ObterEspacoLivreBytes(string caminho) => inner.ObterEspacoLivreBytes(caminho);
        public bool CriarHardlinkOuCopiar(string origem, string destino) => inner.CriarHardlinkOuCopiar(origem, destino);
        public void MoverArquivo(string origem, string destino, bool overwrite = true) => inner.MoverArquivo(origem, destino, overwrite);

        public void RemoverArquivo(string caminho)
        {
            if (string.Equals(Path.GetFullPath(caminho), Path.GetFullPath(lockedPath), StringComparison.OrdinalIgnoreCase))
            {
                throw new IOException("O arquivo está sendo usado por outro processo.");
            }
            inner.RemoverArquivo(caminho);
        }

        public bool DiretorioEstaVazio(string caminho) => inner.DiretorioEstaVazio(caminho);
        public void RemoverDiretorio(string caminho) => inner.RemoverDiretorio(caminho);
        public string? ObterChaveInode(string caminho) => inner.ObterChaveInode(caminho);
        public bool ArquivosCompartilhamInode(string caminhoA, string caminhoB) => inner.ArquivosCompartilhamInode(caminhoA, caminhoB);
        public string? CalcularSha256Arquivo(string caminho) => inner.CalcularSha256Arquivo(caminho);
        public IReadOnlyList<string> ListarArquivosRecursivo(string raiz) => inner.ListarArquivosRecursivo(raiz);
        public IReadOnlyList<string> ListarSubdiretoriosRecursivo(string raiz) => inner.ListarSubdiretoriosRecursivo(raiz);
    }

    private sealed class FakeDownloaderComDiagnostico : Ace.Ports.IDownloaderPort, Ace.Ports.IDownloaderDiagnosticsPort
    {
        private readonly FakeDownloader _inner = new();
        public Dictionary<string, TorrentStatus> Torrents => _inner.Torrents;
        public List<string> TorrentsRemovidos => _inner.TorrentsRemovidos;

        public Task<bool> EstaOnlineAsync(CancellationToken ct = default) => _inner.EstaOnlineAsync(ct);
        public Task<string?> AdicionarTorrentAsync(string magnetUrl, string? savePath = null, string? category = null, CancellationToken ct = default) => _inner.AdicionarTorrentAsync(magnetUrl, savePath, category, ct);
        public Task<TorrentStatus?> ObterStatusTorrentAsync(string torrentHash, CancellationToken ct = default) => _inner.ObterStatusTorrentAsync(torrentHash, ct);
        public Task<IReadOnlyDictionary<string, TorrentStatus>> ObterStatusTorrentsEmLoteAsync(IEnumerable<string> torrentHashes, CancellationToken ct = default) => _inner.ObterStatusTorrentsEmLoteAsync(torrentHashes, ct);
        public Task<IReadOnlyList<TorrentFileEntry>> ListarArquivosTorrentAsync(string torrentHash, CancellationToken ct = default) => _inner.ListarArquivosTorrentAsync(torrentHash, ct);
        public Task<bool> DefinirPrioridadeArquivosAsync(string torrentHash, IEnumerable<int> fileIds, int priority, CancellationToken ct = default) => _inner.DefinirPrioridadeArquivosAsync(torrentHash, fileIds, priority, ct);
        public Task<string?> ObterArquivoPrincipalAsync(string torrentHash, CancellationToken ct = default) => _inner.ObterArquivoPrincipalAsync(torrentHash, ct);
        public Task<string?> ObterArquivoEpisodioAsync(string torrentHash, double episodeNumber, int? seasonNumber = null, CancellationToken ct = default, RecapPolicy recapPolicy = RecapPolicy.Ignorar) => _inner.ObterArquivoEpisodioAsync(torrentHash, episodeNumber, seasonNumber, ct, recapPolicy);
        public Task<bool> EstaConcluidoParaProcessamentoAsync(string torrentHash, double? episodeNumber = null, CancellationToken ct = default) => _inner.EstaConcluidoParaProcessamentoAsync(torrentHash, episodeNumber, ct);
        public Task<bool> MoverTorrentAsync(string torrentHash, string novoSavePath, CancellationToken ct = default) => _inner.MoverTorrentAsync(torrentHash, novoSavePath, ct);
        public Task<bool> RemoverTorrentAsync(string torrentHash, bool apagarDados = false, CancellationToken ct = default) => _inner.RemoverTorrentAsync(torrentHash, apagarDados, ct);

        public Task<DiagnosticoConexaoDownloader> DiagnosticarConexaoAsync(CancellationToken ct = default) =>
            Task.FromResult(new DiagnosticoConexaoDownloader(true, StatusConexaoDownloader.Conectado, "OK"));

        public Task<bool> EncerrarAplicacaoAsync(CancellationToken ct = default) => Task.FromResult(true);

        public Task<IReadOnlyList<TorrentStatus>> ListarTodosTorrentsAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<TorrentStatus>>(Torrents.Values.ToList());
    }
}
