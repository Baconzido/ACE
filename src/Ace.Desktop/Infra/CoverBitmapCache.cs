using Avalonia.Media.Imaging;

namespace Ace.Desktop.Infra;

/// <summary>Cache LRU em memória com decodificação assíncrona e deduplicação de capas em voo.</summary>
public sealed class CoverBitmapCache : IDisposable
{
    public const int MaxItensLru = 250;

    public static CoverBitmapCache Shared { get; } = new();

    private readonly AsyncLruMediaCache<Bitmap> _inner = new(MaxItensLru, maxDownloadsSimultaneos: 4);
    private Func<int, string?, CancellationToken, Task<string?>>? _baixador;

    public void ConfigurarBaixador(Func<int, string?, CancellationToken, Task<string?>>? baixador)
        => _baixador = baixador;

    public void Limpar() => _inner.Limpar();

    public void Dispose() => _inner.Dispose();

    public Bitmap? TentarObterDoCache(int anilistId) => _inner.TentarObterDoCache(anilistId);

    public Task<Bitmap?> ObterOuCarregarAsync(
        int anilistId,
        string? coverLocalPath,
        string? coverUrl,
        CancellationToken ct = default)
        => _inner.ObterOuCarregarAsync(
            anilistId,
            coverLocalPath,
            coverUrl,
            _baixador,
            DecodificarBitmapSeguro,
            ct);

    private static Bitmap DecodificarBitmapSeguro(string caminho)
    {
        using var fs = new FileStream(caminho, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        return Bitmap.DecodeToWidth(fs, 160);
    }
}
