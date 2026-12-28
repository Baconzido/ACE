using System.Globalization;
using System.Text.Json;
using Ace.Domain;
using Ace.Ports;

namespace Ace.Adapters.Integrations;

/// <summary>Gerencia envio e monitoramento de torrents via WebUI REST API v2 do qBittorrent.</summary>
public sealed class QBittorrentWebUiAdapter : IDownloaderPort, IDownloaderDiagnosticsPort, IDisposable
{
    private static readonly HashSet<string> EstadosSeedSeguros = new(StringComparer.Ordinal)
    {
        "uploading", "stalledUP", "queuedUP", "pausedUP", "stoppedUP", "forcedUP",
    };

    private readonly QBittorrentSessionClient _sessao;
    private readonly string _category;
    private readonly Func<string, long> _obterTamanhoArquivoLocal;

    public QBittorrentWebUiAdapter(
        string url = "http://127.0.0.1:18080",
        string username = "ace",
        string password = "",
        string category = "ace",
        HttpClient? httpClient = null,
        TimeSpan? timeout = null,
        bool? verificarPortaLocalTcp = null,
        Func<string, long>? obterTamanhoArquivoLocal = null)
    {
        var baseUrl = (string.IsNullOrWhiteSpace(url) ? "http://127.0.0.1:18080" : url).Trim().TrimEnd('/');
        _category = string.IsNullOrWhiteSpace(category) ? "ace" : category.Trim();
        _obterTamanhoArquivoLocal = obterTamanhoArquivoLocal ?? ObterTamanhoDiscoReal;
        _sessao = new QBittorrentSessionClient(
            baseUrl,
            username ?? string.Empty,
            password ?? string.Empty,
            httpClient,
            timeout,
            verificarPortaLocalTcp);
    }

    /// <summary>Extrai e normaliza o infoHash SHA-1 hexadecimal (40 chars) de uma URI magnet (Hex ou Base32).</summary>
    public static string? ExtrairHashDeMagnet(string? magnetUrl) =>
        MagnetHashParser.ExtrairHashDeMagnet(magnetUrl);

    public Task<DiagnosticoConexaoDownloader> DiagnosticarConexaoAsync(CancellationToken ct = default) =>
        _sessao.DiagnosticarConexaoAsync(ct);

    public async Task<bool> EstaOnlineAsync(CancellationToken ct = default) =>
        (await _sessao.DiagnosticarConexaoAsync(ct).ConfigureAwait(false)).Ok;

    public async Task<bool> EncerrarAplicacaoAsync(CancellationToken ct = default)
    {
        try
        {
            using var resp = await _sessao.EnviarAutenticadoAsync(
                () => new HttpRequestMessage(HttpMethod.Post, $"{_sessao.BaseUrl}/api/v2/app/shutdown"),
                ct).ConfigureAwait(false);
            _sessao.InvalidarSessao();
            return resp.IsSuccessStatusCode;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _sessao.InvalidarSessao();
            return false;
        }
    }

    public async Task<IReadOnlyList<TorrentStatus>> ListarTodosTorrentsAsync(CancellationToken ct = default)
    {
        try
        {
            using var resp = await _sessao.EnviarAutenticadoAsync(
                () => new HttpRequestMessage(HttpMethod.Get, $"{_sessao.BaseUrl}/api/v2/torrents/info"),
                ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                return [];
            }
            return ParsearListaTorrents(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return [];
        }
    }

    public async Task<string?> AdicionarTorrentAsync(
        string magnetUrl,
        string? savePath = null,
        string? category = null,
        CancellationToken ct = default)
    {
        var torrentHash = ExtrairHashDeMagnet(magnetUrl);
        if (string.IsNullOrEmpty(torrentHash))
        {
            return null;
        }

        try
        {
            using var resp = await _sessao.EnviarAutenticadoAsync(() =>
            {
                var campos = new List<KeyValuePair<string, string>>
                {
                    new("urls", magnetUrl),
                    new("category", string.IsNullOrWhiteSpace(category) ? _category : category),
                    new("tags", "ace"),
                };
                if (!string.IsNullOrWhiteSpace(savePath))
                {
                    campos.Add(new("savepath", savePath));
                    campos.Add(new("autoTMM", "false"));
                    campos.Add(new("useDownloadPath", "false"));
                }
                return new HttpRequestMessage(HttpMethod.Post, $"{_sessao.BaseUrl}/api/v2/torrents/add")
                {
                    Content = new FormUrlEncodedContent(campos),
                };
            }, ct).ConfigureAwait(false);

            if (!resp.IsSuccessStatusCode)
            {
                return null;
            }
            var texto = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            return texto.Contains("fail", StringComparison.OrdinalIgnoreCase) ? null : torrentHash;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null;
        }
    }

    public async Task<TorrentStatus?> ObterStatusTorrentAsync(string torrentHash, CancellationToken ct = default)
    {
        var hashNorm = (torrentHash ?? string.Empty).Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(hashNorm))
        {
            return null;
        }

        try
        {
            using var resp = await _sessao.EnviarAutenticadoAsync(
                () => new HttpRequestMessage(HttpMethod.Get, $"{_sessao.BaseUrl}/api/v2/torrents/info?hashes={Uri.EscapeDataString(hashNorm)}"),
                ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                return null;
            }
            var lista = ParsearListaTorrents(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false), hashNorm);
            return lista.FirstOrDefault();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null;
        }
    }

    public async Task<IReadOnlyDictionary<string, TorrentStatus>> ObterStatusTorrentsEmLoteAsync(
        IEnumerable<string> torrentHashes,
        CancellationToken ct = default)
    {
        var unicos = torrentHashes
            .Select(h => (h ?? string.Empty).Trim().ToLowerInvariant())
            .Where(h => !string.IsNullOrEmpty(h))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (unicos.Length == 0)
        {
            return new Dictionary<string, TorrentStatus>();
        }

        try
        {
            var hashesParam = string.Join('|', unicos);
            using var resp = await _sessao.EnviarAutenticadoAsync(
                () => new HttpRequestMessage(HttpMethod.Get, $"{_sessao.BaseUrl}/api/v2/torrents/info?hashes={Uri.EscapeDataString(hashesParam)}"),
                ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                return new Dictionary<string, TorrentStatus>();
            }
            var lista = ParsearListaTorrents(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            return lista
                .Where(t => !string.IsNullOrEmpty(t.Hash))
                .ToDictionary(t => t.Hash, StringComparer.Ordinal);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new Dictionary<string, TorrentStatus>();
        }
    }

    public async Task<IReadOnlyList<TorrentFileEntry>> ListarArquivosTorrentAsync(
        string torrentHash,
        CancellationToken ct = default)
    {
        var status = await ObterStatusTorrentAsync(torrentHash, ct).ConfigureAwait(false);
        return status is null ? [] : await ListarArquivosComStatusAsync(status, ct).ConfigureAwait(false);
    }

    public async Task<bool> DefinirPrioridadeArquivosAsync(
        string torrentHash,
        IEnumerable<int> fileIds,
        int priority,
        CancellationToken ct = default)
    {
        var hashNorm = (torrentHash ?? string.Empty).Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(hashNorm))
        {
            return false;
        }
        var ids = fileIds.ToArray();
        if (ids.Length == 0)
        {
            return true;
        }

        try
        {
            using var resp = await _sessao.EnviarAutenticadoAsync(() => new HttpRequestMessage(HttpMethod.Post, $"{_sessao.BaseUrl}/api/v2/torrents/filePrio")
            {
                Content = new FormUrlEncodedContent(
                [
                    new("hash", hashNorm),
                    new("id", string.Join('|', ids.Select(i => i.ToString(CultureInfo.InvariantCulture)))),
                    new("priority", priority.ToString(CultureInfo.InvariantCulture)),
                ]),
            }, ct).ConfigureAwait(false);
            return resp.IsSuccessStatusCode;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return false;
        }
    }

    public async Task<string?> ObterArquivoPrincipalAsync(string torrentHash, CancellationToken ct = default)
    {
        var status = await ObterStatusTorrentAsync(torrentHash, ct).ConfigureAwait(false);
        if (status is null)
        {
            return null;
        }
        var arquivos = await ListarArquivosComStatusAsync(status, ct).ConfigureAwait(false);
        return ResolverArquivoPrincipal(status, arquivos);
    }

    public async Task<string?> ObterArquivoEpisodioAsync(
        string torrentHash,
        double episodeNumber,
        int? seasonNumber = null,
        CancellationToken ct = default,
        RecapPolicy recapPolicy = RecapPolicy.Ignorar)
    {
        var status = await ObterStatusTorrentAsync(torrentHash, ct).ConfigureAwait(false);
        if (status is null)
        {
            return null;
        }
        var arquivos = await ListarArquivosComStatusAsync(status, ct).ConfigureAwait(false);
        return ResolverArquivoEpisodio(status, arquivos, episodeNumber, seasonNumber, recapPolicy);
    }

    public async Task<bool> EstaConcluidoParaProcessamentoAsync(
        string torrentHash,
        double? episodeNumber = null,
        CancellationToken ct = default)
    {
        var status = await ObterStatusTorrentAsync(torrentHash, ct).ConfigureAwait(false);
        if (status is null || !EstadosSeedSeguros.Contains(status.State))
        {
            return false;
        }

        var arquivos = await ListarArquivosComStatusAsync(status, ct).ConfigureAwait(false);
        if (episodeNumber.HasValue && arquivos.Count > 0)
        {
            var entry = BatchFileResolver.ResolverArquivoEpisodio(arquivos, episodeNumber.Value);
            return entry is not null
                && entry.Priority > 0
                && entry.Progress >= 1.0
                && _obterTamanhoArquivoLocal(entry.FullPath) > 0;
        }

        if (status.Progress < 1.0 || status.AmountLeft != 0)
        {
            return false;
        }

        var caminho = episodeNumber.HasValue
            ? ResolverArquivoEpisodio(status, arquivos, episodeNumber.Value, seasonNumber: null)
            : ResolverArquivoPrincipal(status, arquivos);
        return !string.IsNullOrWhiteSpace(caminho) && _obterTamanhoArquivoLocal(caminho) > 0;
    }

    public async Task<bool> MoverTorrentAsync(string torrentHash, string novoSavePath, CancellationToken ct = default)
    {
        var hashNorm = (torrentHash ?? string.Empty).Trim().ToLowerInvariant();
        var destino = (novoSavePath ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(hashNorm) || string.IsNullOrEmpty(destino))
        {
            return false;
        }
        try
        {
            using var resp = await _sessao.EnviarAutenticadoAsync(() => new HttpRequestMessage(HttpMethod.Post, $"{_sessao.BaseUrl}/api/v2/torrents/setLocation")
            {
                Content = new FormUrlEncodedContent([new("hashes", hashNorm), new("location", destino)]),
            }, ct).ConfigureAwait(false);
            return resp.IsSuccessStatusCode;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return false;
        }
    }

    public async Task<bool> RemoverTorrentAsync(
        string torrentHash,
        bool apagarDados = false,
        CancellationToken ct = default)
    {
        var hashNorm = (torrentHash ?? string.Empty).Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(hashNorm))
        {
            return false;
        }
        try
        {
            using var resp = await _sessao.EnviarAutenticadoAsync(() => new HttpRequestMessage(HttpMethod.Post, $"{_sessao.BaseUrl}/api/v2/torrents/delete")
            {
                Content = new FormUrlEncodedContent(
                [
                    new("hashes", hashNorm),
                    new("deleteFiles", apagarDados ? "true" : "false"),
                ]),
            }, ct).ConfigureAwait(false);
            return resp.IsSuccessStatusCode;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return false;
        }
    }

    private async Task<IReadOnlyList<TorrentFileEntry>> ListarArquivosComStatusAsync(
        TorrentStatus status,
        CancellationToken ct)
    {
        try
        {
            using var resp = await _sessao.EnviarAutenticadoAsync(
                () => new HttpRequestMessage(HttpMethod.Get, $"{_sessao.BaseUrl}/api/v2/torrents/files?hash={Uri.EscapeDataString(status.Hash)}"),
                ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                return [];
            }

            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
            {
                return [];
            }

            var prefixoSavePath = NormalizarPrefixoDiretorio(status.SavePath);
            var resultado = new List<TorrentFileEntry>();
            var idxEnum = 0;
            foreach (var arq in doc.RootElement.EnumerateArray())
            {
                var rel = GetString(arq, "name");
                if (string.IsNullOrEmpty(rel))
                {
                    idxEnum++;
                    continue;
                }

                var full = ResolverCaminhoSeguro(status.SavePath, prefixoSavePath, rel);
                if (full is null)
                {
                    idxEnum++;
                    continue;
                }

                resultado.Add(new TorrentFileEntry(
                    index: GetInt(arq, "index", idxEnum),
                    relativePath: rel,
                    fullPath: full,
                    sizeBytes: GetLong(arq, "size", 0),
                    progress: GetDouble(arq, "progress", status.Progress),
                    priority: GetInt(arq, "priority", 1)));
                idxEnum++;
            }
            return resultado;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return [];
        }
    }

    private static string? ResolverArquivoPrincipal(TorrentStatus status, IReadOnlyList<TorrentFileEntry> arquivos)
    {
        var videos = arquivos.Where(a => BatchFileResolver.EhArquivoVideo(a.RelativePath)).ToList();
        if (videos.Count > 0)
        {
            return videos.MaxBy(v => v.SizeBytes)?.FullPath;
        }
        if (!string.IsNullOrWhiteSpace(status.ContentPath) && BatchFileResolver.EhArquivoVideo(status.ContentPath))
        {
            return Path.GetFullPath(status.ContentPath);
        }
        return null;
    }

    private string? ResolverArquivoEpisodio(
        TorrentStatus status,
        IReadOnlyList<TorrentFileEntry> arquivos,
        double episodeNumber,
        int? seasonNumber,
        RecapPolicy recapPolicy = RecapPolicy.Ignorar)
    {
        if (arquivos.Count > 0)
        {
            return BatchFileResolver.ResolverArquivoEpisodio(arquivos, episodeNumber, seasonNumber, recapPolicy)?.FullPath;
        }
        if (!string.IsNullOrWhiteSpace(status.ContentPath) && BatchFileResolver.EhArquivoVideo(status.ContentPath))
        {
            var caminhoUnico = Path.GetFullPath(status.ContentPath);
            var entryUnica = new TorrentFileEntry(
                index: 0,
                relativePath: Path.GetFileName(caminhoUnico),
                fullPath: caminhoUnico,
                sizeBytes: _obterTamanhoArquivoLocal(caminhoUnico),
                progress: status.Progress);
            return BatchFileResolver.ResolverArquivoEpisodio([entryUnica], episodeNumber, seasonNumber, recapPolicy)?.FullPath;
        }
        return null;
    }

    private static string? NormalizarPrefixoDiretorio(string? savePath)
    {
        if (string.IsNullOrWhiteSpace(savePath))
        {
            return null;
        }
        var abs = Path.GetFullPath(savePath);
        return abs.EndsWith(Path.DirectorySeparatorChar) ? abs : abs + Path.DirectorySeparatorChar;
    }

    private static string? ResolverCaminhoSeguro(string? savePath, string? prefixoSavePath, string relativePath)
    {
        try
        {
            var relNormalizado = relativePath.Replace('/', Path.DirectorySeparatorChar);
            if (prefixoSavePath is null || string.IsNullOrWhiteSpace(savePath))
            {
                return Path.GetFullPath(relNormalizado);
            }
            if (Path.IsPathRooted(relNormalizado))
            {
                return null;
            }
            var combinado = Path.GetFullPath(Path.Combine(savePath, relNormalizado));
            return combinado.StartsWith(prefixoSavePath, StringComparison.OrdinalIgnoreCase)
                ? combinado
                : null;
        }
        catch
        {
            return null;
        }
    }

    private static List<TorrentStatus> ParsearListaTorrents(string json, string hashPadrao = "")
    {
        var lista = new List<TorrentStatus>();
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array)
        {
            return lista;
        }
        foreach (var el in doc.RootElement.EnumerateArray())
        {
            lista.Add(new TorrentStatus(
                hash: GetString(el, "hash", hashPadrao).ToLowerInvariant(),
                name: GetString(el, "name"),
                state: GetString(el, "state"),
                progress: GetDouble(el, "progress", 0.0),
                savePath: GetString(el, "save_path"),
                contentPath: GetString(el, "content_path"),
                amountLeft: GetLong(el, "amount_left", 0)));
        }
        return lista;
    }

    private static long ObterTamanhoDiscoReal(string caminho) =>
        File.Exists(caminho) ? new FileInfo(caminho).Length : 0L;

    private static string GetString(JsonElement el, string prop, string fallback = "") =>
        el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String ? (v.GetString() ?? fallback) : fallback;

    private static int GetInt(JsonElement el, string prop, int fallback) =>
        el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i) ? i : fallback;

    private static long GetLong(JsonElement el, string prop, long fallback) =>
        el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var l) ? l : fallback;

    private static double GetDouble(JsonElement el, string prop, double fallback) =>
        el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d) ? d : fallback;

    public void Dispose() => _sessao.Dispose();
}
