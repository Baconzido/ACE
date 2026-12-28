using System.Diagnostics;
using Ace.Ports;

namespace Ace.Adapters.System;

/// <summary>Implementa abertura de pastas no Explorer e URLs HTTP/HTTPS no navegador padrão.</summary>
public sealed class WindowsSystemLauncher : ISystemLauncherPort
{
    public bool AbrirPasta(string pasta)
    {
        if (string.IsNullOrWhiteSpace(pasta) || !Directory.Exists(pasta))
        {
            return false;
        }
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = Path.GetFullPath(pasta),
                UseShellExecute = true,
            });
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Aceita apenas HTTPS externo ou HTTP em loopback e retorna AbsoluteUri codificada.</summary>
    public static string? ValidarENormalizarUrl(string? url)
    {
        var limpa = (url ?? string.Empty).Trim();
        if (!Uri.TryCreate(limpa, UriKind.Absolute, out var uri))
        {
            return null;
        }
        if (string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return uri.AbsoluteUri;
        }
        if (string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
            && (uri.IsLoopback || uri.DnsSafeHost is "127.0.0.1" or "localhost" or "::1"))
        {
            return uri.AbsoluteUri;
        }
        return null;
    }

    public bool AbrirUrl(string url)
    {
        var normalizada = ValidarENormalizarUrl(url);
        if (normalizada is null)
        {
            return false;
        }
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = normalizada,
                UseShellExecute = true,
            });
            return true;
        }
        catch
        {
            return false;
        }
    }
}
