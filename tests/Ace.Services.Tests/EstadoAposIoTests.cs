using System.Reflection;
using Ace.Domain;
using Ace.Ports;
using Ace.Services.Tests.Fakes;

namespace Ace.Services.Tests;

/// <summary>Regressões: o que foi gravado durante uma espera de I/O não pode ser desfeito por uma cópia antiga.</summary>
public sealed class EstadoAposIoTests
{
    private const string EpId = "1:1";
    private readonly InMemoryRepositoryFake _repo = new();
    private readonly InMemoryFileSystemFake _fs = new();
    private readonly FakeDownloader _downloader = new();

    public EstadoAposIoTests()
    {
        _repo.SalvarObra(1, "Obra", new SearchProfile());
        _repo.SalvarEpisodio(new TrackedEpisode(
            EpId, 1, 1, "2025-01-01T12:00:00Z", EpisodeStatus.ProntoParaAssistir,
            TorrentHash: "h_en", ProcessedFilePath: "/b/x.mkv"));
    }

    [Theory]
    [InlineData("h_pt", true)]
    [InlineData("h_en", false)]
    [InlineData("", false)]
    public async Task ConfirmarSubstituicao_PreservaEstadoGravadoDuranteOEnvioDoTorrent(string hash, bool ativa)
    {
        var srv = CriarServico(nameof(IDownloaderPort.AdicionarTorrentAsync), Task.FromResult<string?>(hash));

        await srv.ConfirmarSubstituicaoAsync(EpId, Release);

        ConferirAssistidoPreservado();
        Assert.Equal(ativa, _repo.ObterEpisodio(EpId)!.EmSubstituicao);
    }

    [Fact]
    public async Task CancelarSubstituicao_PreservaEstadoGravadoDuranteARemocaoDoTorrent()
    {
        _repo.SalvarEpisodio(_repo.ObterEpisodio(EpId)!.ComSubstituicaoPt(true, "h_pt"));
        var srv = CriarServico(nameof(IDownloaderPort.RemoverTorrentAsync), Task.FromResult(true));

        await srv.CancelarSubstituicaoAsync(EpId);

        ConferirAssistidoPreservado();
        Assert.False(_repo.ObterEpisodio(EpId)!.EmSubstituicao);
    }

    [Fact]
    public async Task ConfirmarECancelarSubstituicao_AguardamOCicloEmAndamento()
    {
        using var cicloLock = new SemaphoreSlim(1, 1);
        var srv = new SubstituicaoPtService(_repo, new FakeIndexer(), _downloader, _fs, "/b", cicloLock: cicloLock);

        await cicloLock.WaitAsync();
        var confirmar = srv.ConfirmarSubstituicaoAsync(EpId, Release);
        Assert.False(confirmar.IsCompleted);
        Assert.Empty(_downloader.Torrents);
        cicloLock.Release();
        Assert.True((await confirmar)!.EmSubstituicao);

        await cicloLock.WaitAsync();
        var cancelar = srv.CancelarSubstituicaoAsync(EpId);
        Assert.False(cancelar.IsCompleted);
        cicloLock.Release();
        Assert.False((await cancelar)!.EmSubstituicao);
        Assert.Equal(1, cicloLock.CurrentCount);
    }

    [Fact]
    public async Task FinalizarSubstituicao_DentroDoCiclo_NaoTentaReadquirirOLock()
    {
        using var cicloLock = new SemaphoreSlim(1, 1);
        _repo.SalvarEpisodio(_repo.ObterEpisodio(EpId)!.ComSubstituicaoPt(true, "h_pt"));
        var srv = new SubstituicaoPtService(_repo, new FakeIndexer(), _downloader, _fs, "/b", cicloLock: cicloLock);

        await cicloLock.WaitAsync();
        // Arquivo inexistente leva ao cancelamento interno, que roda com o lock já em posse do ciclo.
        var final = await srv.FinalizarSubstituicaoAsync(EpId, "/b/nao_existe.mkv").WaitAsync(TimeSpan.FromSeconds(5));

        Assert.False(final!.EmSubstituicao);
    }

    [Fact]
    public async Task ReproduzirEpisodio_PreservaEstadoGravadoDuranteAAberturaDoPlayer()
    {
        var player = ProxyIo<IPlayerPort>.Criar(
            new FakePlayer(),
            nameof(IPlayerPort.ReproduzirAsync),
            () => _repo.SalvarEpisodio(_repo.ObterEpisodio(EpId)! with { TorrentHash = "h_novo", FonteLegenda = "ORIGINAL_PT" }),
            Task.FromResult(true));
        var srv = new GerenciadorPlayerService(_repo, player, _fs, "/b", _ => { });

        Assert.True(await srv.ReproduzirEpisodioAsync(EpId));

        var ep = _repo.ObterEpisodio(EpId)!;
        Assert.Equal(EpisodeStatus.EmAndamento, ep.Status);
        Assert.Equal("h_novo", ep.TorrentHash);
        Assert.Equal("ORIGINAL_PT", ep.FonteLegenda);
    }

    private static ReleaseCandidate Release { get; } = new(
        "r", "Obra", 1, false, "g", "1080p", "x264", "magnet:?xt=urn:btih:h_pt", "h_pt", "2025-01-02T12:00:00Z", HasPtSub: true);

    private SubstituicaoPtService CriarServico(string metodo, object retorno) => new(
        _repo,
        new FakeIndexer(),
        ProxyIo<IDownloaderPort>.Criar(_downloader, metodo, MarcarAssistido, retorno),
        _fs,
        "/b");

    private void MarcarAssistido() => _repo.SalvarEpisodio(_repo.ObterEpisodio(EpId)! with
    {
        IsWatched = true,
        Status = EpisodeStatus.Assistido,
        PlaybackPositionMs = 1234,
    });

    private void ConferirAssistidoPreservado()
    {
        var ep = _repo.ObterEpisodio(EpId)!;
        Assert.True(ep.IsWatched);
        Assert.Equal(EpisodeStatus.Assistido, ep.Status);
        Assert.Equal(1234, ep.PlaybackPositionMs);
    }

    /// <summary>Executa uma gravação concorrente no meio do método de I/O escolhido.</summary>
    public class ProxyIo<T> : DispatchProxy where T : class
    {
        private T _alvo = null!;
        private string _metodo = string.Empty;
        private Action _duranteIo = null!;
        private object _retorno = null!;

        public static T Criar(T alvo, string metodo, Action duranteIo, object retorno)
        {
            var proxy = Create<T, ProxyIo<T>>();
            var io = (ProxyIo<T>)(object)proxy;
            (io._alvo, io._metodo, io._duranteIo, io._retorno) = (alvo, metodo, duranteIo, retorno);
            return proxy;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod!.Name != _metodo)
            {
                return targetMethod.Invoke(_alvo, args);
            }
            _duranteIo();
            return _retorno;
        }
    }
}
