using Ace.Domain;

namespace Ace.Domain.Tests;

public sealed class ModelsTests
{
    [Fact]
    public void SearchProfile_RoundtripJsonPreservaChavesSnakeCase()
    {
        var original = new SearchProfile(
            preferredGroups: ["SubsPlease", "Erai-raws"],
            resolution: "1080p",
            codec: "x265",
            targetSubtitleLang: "pt-br",
            recapPolicy: RecapPolicy.BaixarSeparado,
            enableWhisper: true,
            customAliases: ["Frieren S1"],
            startFromEpisode: 2,
            modoDownload: ModoDownload.Faixa,
            onDemandJanela: 4,
            faixaInicio: 2,
            faixaFim: 12,
            preferirBatch: true);

        var json = original.ToJson();
        Assert.Contains("\"preferred_groups\"", json);
        Assert.Contains("\"recap_policy\":\"baixar_separado\"", json);
        Assert.Contains("\"modo_download\":\"FAIXA\"", json);

        var restaurado = SearchProfile.FromJson(json);
        Assert.Equal(original.Resolution, restaurado.Resolution);
        Assert.Equal(original.Codec, restaurado.Codec);
        Assert.Equal(original.RecapPolicy, restaurado.RecapPolicy);
        Assert.Equal(original.EnableWhisper, restaurado.EnableWhisper);
        Assert.Equal(original.ModoDownload, restaurado.ModoDownload);
        Assert.Equal(original.FaixaInicio, restaurado.FaixaInicio);
        Assert.Equal(original.FaixaFim, restaurado.FaixaFim);
        Assert.Equal(original.PreferirBatch, restaurado.PreferirBatch);
        Assert.Equal(original.CustomAliases, restaurado.CustomAliases);
    }

    [Theory]
    [InlineData(ModoDownload.Padrao, null, true)]
    [InlineData(ModoDownload.Faixa, null, true)]
    [InlineData(ModoDownload.OnDemand, null, false)]
    [InlineData(ModoDownload.OnDemand, true, true)]
    [InlineData(ModoDownload.Padrao, false, false)]
    public void ResolverPreferirBatch_AplicaDefaultCoerentePorModo(
        ModoDownload modo, bool? explicito, bool esperado)
    {
        Assert.Equal(esperado, SearchProfile.ResolverPreferirBatch(modo, explicito));
    }

    [Fact]
    public void TrackedEpisode_ComReproducao_MarcaAssistidoAoAtingir85PorCento()
    {
        var ep = new TrackedEpisode("101:ep01", 101, 1.0, "2025-01-01T00:00:00Z");

        var emAndamento = ep.ComReproducao(500_000, 1_000_000);
        Assert.Equal(EpisodeStatus.EmAndamento, emAndamento.Status);
        Assert.False(emAndamento.IsWatched);

        var assistido = ep.ComReproducao(850_000, 1_000_000);
        Assert.Equal(EpisodeStatus.Assistido, assistido.Status);
        Assert.True(assistido.IsWatched);
    }

    [Fact]
    public void TorrentStatus_NormalizaAmountLeftNegativoSemQuebrarInvarianteDeConclusao()
    {
        var semMetadados = new TorrentStatus("ABCD", "Magnet", "metaDL", progress: 1.0, amountLeft: -1);

        Assert.Equal("abcd", semMetadados.Hash);
        Assert.NotEqual(0L, semMetadados.AmountLeft);
        Assert.True(semMetadados.Progress < 1.0);
        Assert.False(semMetadados.Progress >= 1.0 && semMetadados.AmountLeft == 0);

        var concluidoReal = new TorrentStatus("ABCD", "Real", "uploading", progress: 1.0, amountLeft: 0);
        Assert.Equal(1.0, concluidoReal.Progress);
        Assert.Equal(0L, concluidoReal.AmountLeft);
    }

    [Fact]
    public void SearchProfile_MesmosValores_DevemTerIgualdadeEstruturalEHashCodeIdenticos()
    {
        var padraoA = new SearchProfile();
        var padraoB = new SearchProfile();

        Assert.True(padraoA == padraoB);
        Assert.Equal(padraoA, padraoB);
        Assert.Equal(padraoA.GetHashCode(), padraoB.GetHashCode());

        var customA = new SearchProfile(preferredGroups: ["SubsPlease"], customAliases: ["Frieren"]);
        var customB = new SearchProfile(preferredGroups: ["SubsPlease"], customAliases: ["Frieren"]);
        Assert.True(customA == customB);
        Assert.Equal(customA.GetHashCode(), customB.GetHashCode());

        var diferente = new SearchProfile(preferredGroups: ["Erai-raws"], customAliases: ["Frieren"]);
        Assert.NotEqual(customA, diferente);
    }

    [Fact]
    public void SearchProfile_NormalizaFaixaFimMenorQueFaixaInicio()
    {
        var profile = new SearchProfile(modoDownload: ModoDownload.Faixa, faixaInicio: 5, faixaFim: 2);
        Assert.Equal(5, profile.FaixaInicio);
        Assert.Equal(5, profile.FaixaFim);
    }

    [Fact]
    public void TrackedEpisode_ComReproducaoParcialAposAssistido_NaoRebaixaIsWatched()
    {
        var assistido = new TrackedEpisode(
            "101:ep01", 101, 1.0, "2025-01-01T00:00:00Z",
            Status: EpisodeStatus.Assistido,
            IsWatched: true,
            PlaybackPositionMs: 1_000_000,
            DurationMs: 1_000_000);

        var aposReabrir = assistido.ComReproducao(12_000, 1_000_000);
        Assert.True(aposReabrir.IsWatched);
        Assert.Equal(EpisodeStatus.Assistido, aposReabrir.Status);
        Assert.Equal(12_000, aposReabrir.PlaybackPositionMs);
    }
}
