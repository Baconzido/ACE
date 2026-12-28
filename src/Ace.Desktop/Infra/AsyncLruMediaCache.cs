using System.Collections.Concurrent;

namespace Ace.Desktop.Infra;

/// <summary>Motor LRU thread-safe com deduplicação em voo desacoplada de cancelamento e sem use-after-dispose.</summary>
public sealed class AsyncLruMediaCache<TValue> : IDisposable
    where TValue : class, IDisposable
{
    private readonly int _capacidadeMaxima;
    private readonly SemaphoreSlim _semaforoDownload;
    private readonly ConcurrentDictionary<int, Task<TValue?>> _emVoo = new();
    private readonly Lock _lruLock = new();
    private readonly Dictionary<int, (TValue Valor, LinkedListNode<int> No)> _cache = [];
    private readonly LinkedList<int> _ordem = [];

    public AsyncLruMediaCache(int capacidadeMaxima = CoverBitmapCache.MaxItensLru, int maxDownloadsSimultaneos = 4)
    {
        _capacidadeMaxima = Math.Max(1, capacidadeMaxima);
        _semaforoDownload = new SemaphoreSlim(Math.Max(1, maxDownloadsSimultaneos), Math.Max(1, maxDownloadsSimultaneos));
    }

    public int QuantidadeItens
    {
        get { lock (_lruLock) { return _cache.Count; } }
    }

    public int QuantidadeNosOrdem
    {
        get { lock (_lruLock) { return _ordem.Count; } }
    }

    /// <summary>Remove entradas do cache ao vivo sem chamar Dispose nos valores ainda referenciados pela UI.</summary>
    public void Limpar()
    {
        lock (_lruLock)
        {
            _cache.Clear();
            _ordem.Clear();
        }
    }

    /// <summary>Descarta valores explicitamente apenas no encerramento definitivo da aplicação.</summary>
    public void Dispose()
    {
        lock (_lruLock)
        {
            foreach (var item in _cache.Values)
            {
                try { item.Valor.Dispose(); } catch { }
            }
            _cache.Clear();
            _ordem.Clear();
        }
    }

    public TValue? TentarObterDoCache(int chave)
    {
        lock (_lruLock)
        {
            if (!_cache.TryGetValue(chave, out var entrada))
            {
                return null;
            }
            if (entrada.No.List == _ordem)
            {
                _ordem.Remove(entrada.No);
            }
            _ordem.AddFirst(entrada.No);
            return entrada.Valor;
        }
    }

    public async Task<TValue?> ObterOuCarregarAsync(
        int chave,
        string? caminhoLocal,
        string? urlRemota,
        Func<int, string?, CancellationToken, Task<string?>>? baixador,
        Func<string, TValue?> decodificador,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var existente = TentarObterDoCache(chave);
        if (existente is not null)
        {
            return existente;
        }

        var tarefa = _emVoo.GetOrAdd(
            chave,
            _ => CarregarERemoverEmVooAsync(chave, caminhoLocal, urlRemota, baixador, decodificador));

        return await tarefa.WaitAsync(ct).ConfigureAwait(false);
    }

    public void ArmazenarNoLru(int chave, TValue valor)
    {
        lock (_lruLock)
        {
            if (_cache.TryGetValue(chave, out var atual))
            {
                if (atual.No.List == _ordem)
                {
                    _ordem.Remove(atual.No);
                }
                var novoNo = _ordem.AddFirst(chave);
                _cache[chave] = (valor, novoNo);
                return;
            }

            if (_cache.Count >= _capacidadeMaxima && _ordem.Last is { } maisAntigo)
            {
                var chaveRemovida = maisAntigo.Value;
                _ordem.RemoveLast();
                _cache.Remove(chaveRemovida);
            }

            var no = _ordem.AddFirst(chave);
            _cache[chave] = (valor, no);
        }
    }

    private async Task<TValue?> CarregarERemoverEmVooAsync(
        int chave,
        string? caminhoLocal,
        string? urlRemota,
        Func<int, string?, CancellationToken, Task<string?>>? baixador,
        Func<string, TValue?> decodificador)
    {
        try
        {
            return await CarregarSemDuplicarAsync(chave, caminhoLocal, urlRemota, baixador, decodificador)
                .ConfigureAwait(false);
        }
        finally
        {
            _emVoo.TryRemove(chave, out _);
        }
    }

    private async Task<TValue?> CarregarSemDuplicarAsync(
        int chave,
        string? caminhoLocal,
        string? urlRemota,
        Func<int, string?, CancellationToken, Task<string?>>? baixador,
        Func<string, TValue?> decodificador)
    {
        var caminho = caminhoLocal;
        if ((string.IsNullOrWhiteSpace(caminho) || !File.Exists(caminho))
            && !string.IsNullOrWhiteSpace(urlRemota)
            && baixador is not null)
        {
            await _semaforoDownload.WaitAsync(CancellationToken.None).ConfigureAwait(false);
            try
            {
                caminho = await baixador(chave, urlRemota, CancellationToken.None).ConfigureAwait(false);
            }
            catch
            {
                caminho = null;
            }
            finally
            {
                _semaforoDownload.Release();
            }
        }

        if (string.IsNullOrWhiteSpace(caminho) || !File.Exists(caminho))
        {
            return null;
        }

        try
        {
            var valor = await Task.Run(() => decodificador(caminho)).ConfigureAwait(false);
            if (valor is not null)
            {
                ArmazenarNoLru(chave, valor);
            }
            return valor;
        }
        catch
        {
            return null;
        }
    }
}
