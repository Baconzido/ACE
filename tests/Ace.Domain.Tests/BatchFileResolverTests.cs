using Ace.Domain;

namespace Ace.Domain.Tests;

public sealed class BatchFileResolverTests
{
    [Theory]
    [InlineData("Extras/NCOP01.mkv", true)]
    [InlineData("Specials/Interview.mkv", true)]
    [InlineData("[Group] Anime - NCED1 (1080p).mkv", true)]
    [InlineData("[Group] Anime - PV02.mp4", true)]
    [InlineData("[Group] Anime - 05 (1080p).mkv", false)]
    public void EhArquivoExtra_IdentificaExtrasEPermiteEpisodiosNormais(string caminho, bool esperadoExtra)
    {
        Assert.Equal(esperadoExtra, BatchFileResolver.EhArquivoExtra(caminho));
    }

    [Fact]
    public void ResolverArquivoEpisodio_SemFallbackParaMaiorMkvEmMultiVideo()
    {
        var arquivos = new List<TorrentFileEntry>
        {
            new(0, "Extras/NCOP1.mkv", @"D:\Dl\Extras\NCOP1.mkv", 200_000_000),
            new(1, "Season 02/Anime S02E01.mkv", @"D:\Dl\Season 02\Anime S02E01.mkv", 500_000_000),
            new(2, "Season 02/Anime S02E02.mkv", @"D:\Dl\Season 02\Anime S02E02.mkv", 510_000_000),
        };

        var ep2 = BatchFileResolver.ResolverArquivoEpisodio(arquivos, 2.0, seasonNumber: 2);
        Assert.NotNull(ep2);
        Assert.Equal(2, ep2!.Index);

        var epInexistente = BatchFileResolver.ResolverArquivoEpisodio(arquivos, 9.0, seasonNumber: 2);
        Assert.Null(epInexistente);

        var epTemporadaErrada = BatchFileResolver.ResolverArquivoEpisodio(arquivos, 1.0, seasonNumber: 1);
        Assert.Null(epTemporadaErrada);
    }

    [Fact]
    public void MapearEpisodiosDoBatch_IgnoraRecapQuandoPoliticaIgnorar()
    {
        var arquivos = new List<TorrentFileEntry>
        {
            new(0, "Anime - 04.mkv", @"D:\Dl\04.mkv", 400_000_000),
            new(1, "Anime - 04.5.mkv", @"D:\Dl\04.5.mkv", 300_000_000),
            new(2, "Anime - 05.mkv", @"D:\Dl\05.mkv", 420_000_000),
        };

        var mapaIgnorar = BatchFileResolver.MapearEpisodiosDoBatch(arquivos, recapPolicy: RecapPolicy.Ignorar);
        Assert.Equal([4.0, 5.0], mapaIgnorar.Keys.Order().ToArray());

        var mapaBaixar = BatchFileResolver.MapearEpisodiosDoBatch(arquivos, recapPolicy: RecapPolicy.BaixarSeparado);
        Assert.Equal([4.0, 4.5, 5.0], mapaBaixar.Keys.Order().ToArray());
    }

    [Theory]
    [InlineData("Shomin Sample - 01 [1080p].mkv", 1.0, 1)]
    [InlineData("Dungeon Meshi - 01 - Delicious Menu.mkv", 1.0, 1)]
    [InlineData("Sonic X - 01 [1080p].mkv", 1.0, 1)]
    [InlineData("Anime - 04 - Act II [1080p].mkv", 4.0, 1)]
    [InlineData("[SubsPlease] Kaiju No. 8 - 09 (1080p) [ABCD1234].mkv", 9.0, 1)]
    [InlineData("[SubsPlease] Steins;Gate 0 - 01 (1080p).mkv", 1.0, 1)]
    public void ResolverArquivoEpisodio_NaoDescartaSampleMenuNoTituloNemRomanoNoSubtituloOuSonicX(
        string caminho,
        double epEsperado,
        int seasonNumber)
    {
        var arquivos = new List<TorrentFileEntry>
        {
            new(0, caminho, $@"D:\Dl\{caminho}", 500_000_000),
            new(1, "Extras/Sample.mkv", @"D:\Dl\Extras\Sample.mkv", 50_000_000),
            new(2, "Anime - NCOP.mkv", @"D:\Dl\Anime - NCOP.mkv", 80_000_000),
        };

        Assert.False(BatchFileResolver.EhArquivoExtra(caminho));
        var resolvido = BatchFileResolver.ResolverArquivoEpisodio(arquivos, epEsperado, seasonNumber: seasonNumber);
        Assert.NotNull(resolvido);
        Assert.Equal(0, resolvido!.Index);
    }

    [Fact]
    public void ResolverArquivoEpisodio_ComRecapPolicyBaixarSeparado_ResolveEpisodioMeioEmBatch()
    {
        var arquivos = new List<TorrentFileEntry>
        {
            new(0, "Anime - 06.mkv", @"D:\Dl\Anime - 06.mkv", 420_000_000),
            new(1, "Anime - 06.5.mkv", @"D:\Dl\Anime - 06.5.mkv", 310_000_000),
            new(2, "Anime - 07.mkv", @"D:\Dl\Anime - 07.mkv", 430_000_000),
        };

        Assert.Null(BatchFileResolver.ResolverArquivoEpisodio(arquivos, 6.5, recapPolicy: RecapPolicy.Ignorar));

        var recap = BatchFileResolver.ResolverArquivoEpisodio(arquivos, 6.5, recapPolicy: RecapPolicy.BaixarSeparado);
        Assert.NotNull(recap);
        Assert.Equal(1, recap!.Index);
    }

    [Theory]
    [InlineData("Extras/Sample.mkv", true)]
    [InlineData("Sample/Anime - 01.mkv", true)]
    [InlineData("Menus/BDMenu01.mkv", true)]
    [InlineData("[Group] Anime - Sample.mkv", true)]
    [InlineData("Anime_sample.mkv", true)]
    [InlineData("[Group] Anime - Menu.mkv", true)]
    [InlineData("[Group] Anime - 01 [Sample].mkv", true)]
    [InlineData("[Group] Anime (Menu) [1080p].mkv", true)]
    [InlineData("Anime - NCOP.mkv", true)]
    [InlineData("Shomin Sample - 01 [1080p].mkv", false)]
    [InlineData("Dungeon Meshi - 01 - Delicious Menu.mkv", false)]
    public void EhArquivoExtra_RestringeSampleEMenuAContextoDeExtra(string caminho, bool esperadoExtra)
    {
        Assert.Equal(esperadoExtra, BatchFileResolver.EhArquivoExtra(caminho));
    }
}
