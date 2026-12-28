using System.Collections.ObjectModel;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Ace.Domain;

/// <summary>Entrada imutável de arquivo individual pertencente a um torrent.</summary>
public sealed record TorrentFileEntry
{
    public int Index { get; init; }
    public string RelativePath { get; init; }
    public string FullPath { get; init; }
    public long SizeBytes { get; init; }
    public double Progress { get; init; }
    public int Priority { get; init; }

    public TorrentFileEntry(
        int index,
        string relativePath,
        string fullPath,
        long sizeBytes,
        double progress = 0.0,
        int priority = 1)
    {
        Index = index;
        RelativePath = relativePath ?? string.Empty;
        FullPath = fullPath ?? string.Empty;
        SizeBytes = Math.Max(0, sizeBytes);
        Progress = Math.Clamp(progress, 0.0, 1.0);
        Priority = priority;
    }
}

/// <summary>Resultado imutável da reconciliação local de pacotes de temporada (Batches).</summary>
public sealed record ResultadoReconciliacaoBatch(
    int AnilistId,
    int ArquivosMapeados = 0,
    int EpisodiosCorrigidos = 0,
    int EpisodiosAtualizadosPt = 0,
    int EpisodiosVinculados = 0,
    string Mensagem = "");

/// <summary>Resultado imutável da deduplicação NTFS via hardlinks na Biblioteca.</summary>
public sealed record ResultadoOtimizacaoBiblioteca(
    int ArquivosVerificados = 0,
    int HardlinksCriados = 0,
    long BytesEconomizados = 0,
    int JaHardlinks = 0,
    int IgnoradosDiferentes = 0,
    IReadOnlyList<string>? Erros = null,
    string Mensagem = "")
{
    public IReadOnlyList<string> ErrosList { get; } = StructuralEquality.CongelarLista(Erros);

    public bool Equals(ResultadoOtimizacaoBiblioteca? other)
    {
        if (ReferenceEquals(this, other)) { return true; }
        if (other is null) { return false; }
        return ArquivosVerificados == other.ArquivosVerificados
            && HardlinksCriados == other.HardlinksCriados
            && BytesEconomizados == other.BytesEconomizados
            && JaHardlinks == other.JaHardlinks
            && IgnoradosDiferentes == other.IgnoradosDiferentes
            && StructuralEquality.ListasIguais(ErrosList, other.ErrosList)
            && string.Equals(Mensagem, other.Mensagem, StringComparison.Ordinal);
    }

    public override int GetHashCode() => HashCode.Combine(
        ArquivosVerificados,
        HardlinksCriados,
        BytesEconomizados,
        JaHardlinks,
        IgnoradosDiferentes,
        StructuralEquality.HashLista(ErrosList),
        Mensagem);
}

/// <summary>Snapshot imutável do estado e progresso de um torrent.</summary>
public sealed record TorrentStatus
{
    public string Hash { get; init; }
    public string Name { get; init; }
    public string State { get; init; }
    public double Progress { get; init; }
    public string SavePath { get; init; }
    public string ContentPath { get; init; }
    public long AmountLeft { get; init; }
    public bool MetadadosIndisponiveis => AmountLeft < 0;

    public TorrentStatus(
        string hash,
        string name = "",
        string state = "",
        double progress = 0.0,
        string savePath = "",
        string contentPath = "",
        long amountLeft = 0)
    {
        Hash = (hash ?? string.Empty).Trim().ToLowerInvariant();
        Name = name ?? string.Empty;
        State = state ?? string.Empty;
        var metadadosAusentes = amountLeft < 0;
        Progress = metadadosAusentes ? 0.0 : Math.Clamp(progress, 0.0, 1.0);
        SavePath = savePath ?? string.Empty;
        ContentPath = contentPath ?? string.Empty;
        AmountLeft = metadadosAusentes ? -1L : amountLeft;
    }
}

/// <summary>Entidade de domínio imutável representando uma obra acompanhada na Watchlist.</summary>
public sealed record TrackedMedia(
    int AnilistId,
    string CanonicalTitle,
    SearchProfile Profile,
    string? TitleRomaji = null,
    string? TitleEnglish = null,
    string? TitleNative = null,
    int? TotalEpisodes = null,
    string? Studio = null,
    string? CoverUrl = null,
    string? CoverLocalPath = null);

/// <summary>Slot de exibição de episódio no calendário de uma obra.</summary>
public sealed record AiringScheduleSlot(
    [property: JsonPropertyName("episode")] int? Episode = null,
    [property: JsonPropertyName("airingAt")] long? AiringAt = null,
    [property: JsonPropertyName("airing_at_utc")] string? AiringAtUtc = null);

/// <summary>Entrada imutável de catálogo da temporada ou busca global de obras.</summary>
public sealed record SeasonCatalogEntry
{
    [JsonPropertyName("anilist_id")]
    public int AnilistId { get; init; }

    [JsonPropertyName("mal_id")]
    public int? MalId { get; init; }

    [JsonPropertyName("canonical_title")]
    public string CanonicalTitle { get; init; }

    [JsonPropertyName("subtitle_romaji")]
    public string? SubtitleRomaji { get; init; }

    [JsonPropertyName("english_title")]
    public string? EnglishTitle { get; init; }

    [JsonPropertyName("aliases")]
    public IReadOnlyList<string> Aliases { get; init; }

    [JsonPropertyName("studio")]
    public string? Studio { get; init; }

    [JsonPropertyName("episodes")]
    public int? Episodes { get; init; }

    [JsonPropertyName("status")]
    public string? Status { get; init; }

    [JsonPropertyName("synopsis_short")]
    public string SynopsisShort { get; init; }

    [JsonPropertyName("cover_url")]
    public string? CoverUrl { get; init; }

    [JsonPropertyName("cover_local_path")]
    public string? CoverLocalPath { get; init; }

    [JsonPropertyName("next_episode_number")]
    public int? NextEpisodeNumber { get; init; }

    [JsonPropertyName("next_airing_at_utc")]
    public string? NextAiringAtUtc { get; init; }

    [JsonPropertyName("weekday_index")]
    public int WeekdayIndex { get; init; }

    [JsonPropertyName("airing_time_local")]
    public string AiringTimeLocal { get; init; }

    [JsonPropertyName("airing_schedule")]
    public IReadOnlyList<AiringScheduleSlot> AiringSchedule { get; init; }

    [JsonPropertyName("is_tracked")]
    public bool IsTracked { get; init; }

    [JsonPropertyName("is_delayed")]
    public bool IsDelayed { get; init; }

    [JsonPropertyName("popularity")]
    public int Popularity { get; init; }

    [JsonConstructor]
    public SeasonCatalogEntry(
        int anilistId,
        string canonicalTitle,
        int? malId = null,
        string? subtitleRomaji = null,
        string? englishTitle = null,
        IReadOnlyList<string>? aliases = null,
        string? studio = null,
        int? episodes = null,
        string? status = null,
        string synopsisShort = "",
        string? coverUrl = null,
        string? coverLocalPath = null,
        int? nextEpisodeNumber = null,
        string? nextAiringAtUtc = null,
        int weekdayIndex = 0,
        string airingTimeLocal = "--:--",
        IReadOnlyList<AiringScheduleSlot>? airingSchedule = null,
        bool isTracked = false,
        bool isDelayed = false,
        int popularity = 0)
    {
        AnilistId = anilistId;
        MalId = malId;
        CanonicalTitle = string.IsNullOrEmpty(canonicalTitle) ? $"AniList {anilistId}" : canonicalTitle;
        SubtitleRomaji = subtitleRomaji;
        EnglishTitle = englishTitle;
        Aliases = StructuralEquality.CongelarLista(aliases);
        Studio = studio;
        Episodes = episodes;
        Status = status;
        SynopsisShort = synopsisShort ?? string.Empty;
        CoverUrl = coverUrl;
        CoverLocalPath = coverLocalPath;
        NextEpisodeNumber = nextEpisodeNumber;
        NextAiringAtUtc = nextAiringAtUtc;
        WeekdayIndex = weekdayIndex;
        AiringTimeLocal = string.IsNullOrEmpty(airingTimeLocal) ? "--:--" : airingTimeLocal;
        AiringSchedule = StructuralEquality.CongelarLista(airingSchedule);
        IsTracked = isTracked;
        IsDelayed = isDelayed;
        Popularity = popularity;
    }

    public bool Equals(SeasonCatalogEntry? other)
    {
        if (ReferenceEquals(this, other)) { return true; }
        if (other is null) { return false; }
        return AnilistId == other.AnilistId
            && MalId == other.MalId
            && string.Equals(CanonicalTitle, other.CanonicalTitle, StringComparison.Ordinal)
            && string.Equals(SubtitleRomaji, other.SubtitleRomaji, StringComparison.Ordinal)
            && string.Equals(EnglishTitle, other.EnglishTitle, StringComparison.Ordinal)
            && StructuralEquality.ListasIguais(Aliases, other.Aliases)
            && string.Equals(Studio, other.Studio, StringComparison.Ordinal)
            && Episodes == other.Episodes
            && string.Equals(Status, other.Status, StringComparison.Ordinal)
            && string.Equals(SynopsisShort, other.SynopsisShort, StringComparison.Ordinal)
            && string.Equals(CoverUrl, other.CoverUrl, StringComparison.Ordinal)
            && string.Equals(CoverLocalPath, other.CoverLocalPath, StringComparison.Ordinal)
            && NextEpisodeNumber == other.NextEpisodeNumber
            && string.Equals(NextAiringAtUtc, other.NextAiringAtUtc, StringComparison.Ordinal)
            && WeekdayIndex == other.WeekdayIndex
            && string.Equals(AiringTimeLocal, other.AiringTimeLocal, StringComparison.Ordinal)
            && StructuralEquality.ListasIguais(AiringSchedule, other.AiringSchedule)
            && IsTracked == other.IsTracked
            && IsDelayed == other.IsDelayed
            && Popularity == other.Popularity;
    }

    public override int GetHashCode()
    {
        var hc = new HashCode();
        hc.Add(AnilistId);
        hc.Add(MalId);
        hc.Add(CanonicalTitle);
        hc.Add(SubtitleRomaji);
        hc.Add(EnglishTitle);
        hc.Add(StructuralEquality.HashLista(Aliases));
        hc.Add(Studio);
        hc.Add(Episodes);
        hc.Add(Status);
        hc.Add(SynopsisShort);
        hc.Add(CoverUrl);
        hc.Add(CoverLocalPath);
        hc.Add(NextEpisodeNumber);
        hc.Add(NextAiringAtUtc);
        hc.Add(WeekdayIndex);
        hc.Add(AiringTimeLocal);
        hc.Add(StructuralEquality.HashLista(AiringSchedule));
        hc.Add(IsTracked);
        hc.Add(IsDelayed);
        hc.Add(Popularity);
        return hc.ToHashCode();
    }

    /// <summary>Retorna cópia da entrada com flag de acompanhamento atualizada.</summary>
    public SeasonCatalogEntry ComTracked(bool isTracked) => this with { IsTracked = isTracked };
}

/// <summary>Calendário e metadados atualizados de uma obra obtidos fora da grade sazonal.</summary>
public sealed record CalendarioObraAniList
{
    public int? Episodes { get; init; }
    public string? Status { get; init; }
    public int? NextEpisodeNumber { get; init; }
    public DateTimeOffset? NextAiringAtUtc { get; init; }
    public IReadOnlyDictionary<int, DateTimeOffset> AiringSchedule { get; init; }

    public CalendarioObraAniList(
        int? episodes,
        string? status,
        int? nextEpisodeNumber,
        DateTimeOffset? nextAiringAtUtc,
        IReadOnlyDictionary<int, DateTimeOffset>? airingSchedule)
    {
        Episodes = episodes;
        Status = status;
        NextEpisodeNumber = nextEpisodeNumber;
        NextAiringAtUtc = nextAiringAtUtc;
        AiringSchedule = StructuralEquality.CongelarDicionario(airingSchedule);
    }

    public bool Equals(CalendarioObraAniList? other)
    {
        if (ReferenceEquals(this, other)) { return true; }
        if (other is null) { return false; }
        return Episodes == other.Episodes
            && string.Equals(Status, other.Status, StringComparison.Ordinal)
            && NextEpisodeNumber == other.NextEpisodeNumber
            && NextAiringAtUtc == other.NextAiringAtUtc
            && StructuralEquality.DicionariosIguais(AiringSchedule, other.AiringSchedule);
    }

    public override int GetHashCode() => HashCode.Combine(
        Episodes,
        Status,
        NextEpisodeNumber,
        NextAiringAtUtc,
        StructuralEquality.HashDicionario(AiringSchedule));
}

/// <summary>Value Object imutável para diagnóstico granular de conexão do downloader.</summary>
public sealed record DiagnosticoConexaoDownloader(
    bool Ok,
    StatusConexaoDownloader Codigo,
    string Mensagem,
    string? VersaoApp = null,
    string UrlTestada = "");
