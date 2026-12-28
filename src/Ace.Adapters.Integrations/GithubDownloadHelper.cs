using System.IO.Compression;
using System.Net;

namespace Ace.Adapters.Integrations;

/// <summary>Operações seguras de download streaming HTTPS GitHub e extração ZIP anti-Zip-Slip e anti-Zip-Bomb.</summary>
public static class GithubDownloadHelper
{
    public const long LimitePadraoBytesDescompactados = 600L * 1024 * 1024;
    public const int LimitePadraoEntradasZip = 10_000;
    private const int MaxRedirects = 5;

    public static async Task<string> BaixarTextoSeguroAsync(
        HttpClient httpClient,
        string url,
        CancellationToken ct = default)
    {
        using var resp = await EnviarComRedirectsValidadosAsync(
            httpClient,
            url,
            HttpCompletionOption.ResponseContentRead,
            ct).ConfigureAwait(false);
        return await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
    }

    public static async Task BaixarArquivoSeguroAsync(
        HttpClient httpClient,
        string url,
        string caminhoDestino,
        Action<double, string>? aoProgredir = null,
        CancellationToken ct = default)
    {
        var destinoAbs = Path.GetFullPath(caminhoDestino);
        var pastaPai = Path.GetDirectoryName(destinoAbs);
        if (!string.IsNullOrEmpty(pastaPai))
        {
            Directory.CreateDirectory(pastaPai);
        }

        var caminhoParcial = $"{destinoAbs}.{Guid.NewGuid():N}.part";
        try
        {
            using var resp = await EnviarComRedirectsValidadosAsync(
                httpClient,
                url,
                HttpCompletionOption.ResponseHeadersRead,
                ct).ConfigureAwait(false);

            var totalBytes = resp.Content.Headers.ContentLength ?? -1L;
            await using (var origem = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            await using (var destino = new FileStream(caminhoParcial, FileMode.Create, FileAccess.Write, FileShare.None, 65536, useAsync: true))
            {
                var buffer = new byte[65536];
                long lidos = 0;
                int n;
                while ((n = await origem.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    await destino.WriteAsync(buffer.AsMemory(0, n), ct).ConfigureAwait(false);
                    lidos += n;
                    if (aoProgredir is not null && totalBytes > 0)
                    {
                        var frac = Math.Clamp((double)lidos / totalBytes, 0.0, 1.0);
                        aoProgredir(frac, $"Baixando pacote ({Math.Round(frac * 100)}%)...");
                    }
                }
            }

            File.Move(caminhoParcial, destinoAbs, overwrite: true);
        }
        catch
        {
            TentarRemoverParcial(caminhoParcial);
            throw;
        }
    }

    public static void ExtrairZipSeguro(
        string caminhoZip,
        string pastaDestino,
        long maxBytesDescompactados = LimitePadraoBytesDescompactados,
        int maxEntradas = LimitePadraoEntradasZip)
    {
        var raiz = Path.GetFullPath(pastaDestino);
        Directory.CreateDirectory(raiz);
        var prefixoRaiz = raiz.EndsWith(Path.DirectorySeparatorChar)
            ? raiz
            : raiz + Path.DirectorySeparatorChar;

        using var archive = ZipFile.OpenRead(caminhoZip);
        if (archive.Entries.Count > maxEntradas)
        {
            throw new InvalidOperationException($"Pacote ZIP excede o limite de entradas permitidas ({maxEntradas}).");
        }

        long totalBytesExtraidos = 0;
        var buffer = new byte[65536];

        foreach (var entry in archive.Entries)
        {
            var caminhoRelativo = entry.FullName.Replace('/', Path.DirectorySeparatorChar);
            var destino = Path.GetFullPath(Path.Combine(raiz, caminhoRelativo));
            if (!destino.StartsWith(prefixoRaiz, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(destino, raiz, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"Entrada ZIP insegura bloqueada (Zip-Slip): {entry.FullName}");
            }

            if (string.IsNullOrEmpty(entry.Name))
            {
                Directory.CreateDirectory(destino);
                continue;
            }

            var pai = Path.GetDirectoryName(destino);
            if (!string.IsNullOrEmpty(pai))
            {
                Directory.CreateDirectory(pai);
            }

            using var origem = entry.Open();
            using var saida = new FileStream(destino, FileMode.Create, FileAccess.Write, FileShare.None);
            int lidos;
            while ((lidos = origem.Read(buffer, 0, buffer.Length)) > 0)
            {
                totalBytesExtraidos += lidos;
                if (totalBytesExtraidos > maxBytesDescompactados)
                {
                    throw new InvalidOperationException($"Extração ZIP bloqueada (cota máxima de {maxBytesDescompactados} bytes excedida).");
                }
                saida.Write(buffer, 0, lidos);
            }
        }
    }

    private static async Task<HttpResponseMessage> EnviarComRedirectsValidadosAsync(
        HttpClient httpClient,
        string urlInicial,
        HttpCompletionOption completionOption,
        CancellationToken ct)
    {
        var urlAtual = urlInicial;
        for (var hop = 0; hop <= MaxRedirects; hop++)
        {
            GithubReleaseAdapter.ValidarUrlGithubHttps(urlAtual);
            using var req = new HttpRequestMessage(HttpMethod.Get, urlAtual);
            req.Headers.TryAddWithoutValidation("User-Agent", "ACE-Updater");

            var resp = await httpClient.SendAsync(req, completionOption, ct).ConfigureAwait(false);
            if (EhRedirect(resp.StatusCode) && resp.Headers.Location is { } location)
            {
                var proximo = location.IsAbsoluteUri
                    ? location.ToString()
                    : new Uri(new Uri(urlAtual), location).ToString();
                resp.Dispose();
                GithubReleaseAdapter.ValidarUrlGithubHttps(proximo);
                urlAtual = proximo;
                continue;
            }

            resp.EnsureSuccessStatusCode();
            ValidarDestinoPosRedirect(resp);
            return resp;
        }
        throw new InvalidOperationException("Limite de redirecionamentos excedido ao acessar o GitHub.");
    }

    private static bool EhRedirect(HttpStatusCode status) =>
        status is HttpStatusCode.MovedPermanently
            or HttpStatusCode.Found
            or HttpStatusCode.SeeOther
            or HttpStatusCode.TemporaryRedirect
            or HttpStatusCode.PermanentRedirect;

    private static void ValidarDestinoPosRedirect(HttpResponseMessage resp)
    {
        var uriFinal = resp.RequestMessage?.RequestUri?.ToString();
        if (!string.IsNullOrWhiteSpace(uriFinal))
        {
            GithubReleaseAdapter.ValidarUrlGithubHttps(uriFinal);
        }
    }

    private static void TentarRemoverParcial(string caminho)
    {
        try
        {
            if (File.Exists(caminho))
            {
                File.Delete(caminho);
            }
        }
        catch
        {
            // Ignora falha ao remover temporário incompleto.
        }
    }
}
