using System.Collections.Concurrent;
using Ace.Domain;
using Ace.Ports;

namespace Ace.Desktop.Controllers;

/// <summary>Cache thread-safe em memória de progresso de torrents com refresh assíncrono não-bloqueante.</summary>
internal sealed class TorrentProgressCache : IDisposable
{
    private const double LimiarMudancaSignificativa = 0.005;
    private static readonly long IntervaloDebounceTicks = TimeSpan.FromMilliseconds(1000).Ticks;

    private readonly ConcurrentDictionary<string, double> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _refreshLock = new(1, 1);
    private readonly CancellationTokenSource _disposeCts = new();
    private long _ultimoRefreshTicks;
    private int _disposed;

    public IReadOnlyDictionary<string, TorrentStatus>? MontarProgressosDoCache(string[] hashes)
    {
        if (hashes.Length == 0)
        {
            _cache.Clear();
            return null;
        }

        Dictionary<string, TorrentStatus>? resultado = null;
        foreach (var hash in hashes)
        {
            if (_cache.TryGetValue(hash, out var prog))
            {
                resultado ??= new Dictionary<string, TorrentStatus>(StringComparer.OrdinalIgnoreCase);
                resultado[hash] = new TorrentStatus(hash, progress: prog);
            }
        }
        return resultado;
    }

    public void AgendarAtualizacaoEmSegundoPlano(
        string[] hashes,
        Func<IDownloaderPort> downloaderProvider,
        Action notificarAtualizacao)
    {
        if (Volatile.Read(ref _disposed) != 0 || hashes.Length == 0) { return; }

        var todosEmCache = hashes.All(h => _cache.ContainsKey(h));
        var agora = DateTime.UtcNow.Ticks;
        var ultimo = Volatile.Read(ref _ultimoRefreshTicks);
        if (todosEmCache && agora - ultimo < IntervaloDebounceTicks) { return; }
        if (!_refreshLock.Wait(0)) { return; }

        _ = Task.Run(async () =>
        {
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(_disposeCts.Token);
                cts.CancelAfter(TimeSpan.FromSeconds(2));
                var statusMap = await downloaderProvider().ObterStatusTorrentsEmLoteAsync(hashes, cts.Token).ConfigureAwait(false);
                Volatile.Write(ref _ultimoRefreshTicks, DateTime.UtcNow.Ticks);

                var mudou = false;
                var ativos = new HashSet<string>(hashes, StringComparer.OrdinalIgnoreCase);
                foreach (var hash in hashes)
                {
                    if (!statusMap.TryGetValue(hash, out var st)) { continue; }
                    var novoProg = Math.Clamp(st.Progress, 0.0, 1.0);
                    if (!_cache.TryGetValue(hash, out var anterior) || Math.Abs(novoProg - anterior) >= LimiarMudancaSignificativa)
                    {
                        _cache[hash] = novoProg;
                        mudou = true;
                    }
                }
                foreach (var chave in _cache.Keys.ToArray())
                {
                    if (!ativos.Contains(chave) && _cache.TryRemove(chave, out _)) { mudou = true; }
                }

                if (mudou && Volatile.Read(ref _disposed) == 0)
                {
                    notificarAtualizacao();
                }
            }
            catch
            {
                // Falha transitória ou cancelamento no shutdown não interrompe a UI.
            }
            finally
            {
                try { _refreshLock.Release(); }
                catch (ObjectDisposedException) { }
            }
        });
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) { return; }
        _disposeCts.Cancel();
        _disposeCts.Dispose();
    }
}
