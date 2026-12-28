using System.Text.RegularExpressions;

namespace Ace.Adapters.Integrations;

/// <summary>Extrai e normaliza infoHashes BitTorrent (Hex-40 e Base32-32) de URIs magnet.</summary>
public static class MagnetHashParser
{
    private static readonly Regex ReBtih = new(
        @"(?:^|[?&])xt=urn:btih:([A-Za-z0-9]+)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex ReHex40 = new("^[0-9a-fA-F]{40}$", RegexOptions.Compiled);

    /// <summary>Extrai e normaliza o infoHash SHA-1 hexadecimal (40 chars) de uma URI magnet (Hex ou Base32).</summary>
    public static string? ExtrairHashDeMagnet(string? magnetUrl)
    {
        if (string.IsNullOrWhiteSpace(magnetUrl))
        {
            return null;
        }
        var match = ReBtih.Match(magnetUrl.Trim());
        if (!match.Success)
        {
            return null;
        }
        var bruto = match.Groups[1].Value;
        if (ReHex40.IsMatch(bruto))
        {
            return bruto.ToLowerInvariant();
        }
        if (bruto.Length == 32)
        {
            var bytes = DecodeBase32(bruto);
            return bytes is { Length: 20 } ? Convert.ToHexStringLower(bytes) : null;
        }
        return null;
    }

    private static byte[]? DecodeBase32(string input)
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var buffer = 0;
        var bitsLeft = 0;
        var output = new List<byte>();
        foreach (var ch in input.ToUpperInvariant())
        {
            var val = alphabet.IndexOf(ch);
            if (val < 0)
            {
                return null;
            }
            buffer = (buffer << 5) | val;
            bitsLeft += 5;
            if (bitsLeft >= 8)
            {
                bitsLeft -= 8;
                output.Add((byte)((buffer >> bitsLeft) & 0xFF));
            }
        }
        return [.. output];
    }
}
