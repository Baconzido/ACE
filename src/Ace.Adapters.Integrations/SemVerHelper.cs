using System.Text.Json;
using System.Text.RegularExpressions;

namespace Ace.Adapters.Integrations;

/// <summary>Utilitários SemVer, seleção de assets e manifesto local do TradutorDeLegendas.</summary>
public static class SemVerHelper
{
    public const string NomeManifestoTradutor = ".versao.json";

    private static readonly Regex ReSemVer = new(@"v?(\d+)\.(\d+)\.(\d+)", RegexOptions.Compiled);

    public static (int Major, int Minor, int Patch) ParsearSemVer(string? versao)
    {
        var texto = (versao ?? string.Empty).Trim();
        var m = ReSemVer.Match(texto);
        if (!m.Success)
        {
            return (0, 0, 0);
        }
        return (
            int.Parse(m.Groups[1].Value, global::System.Globalization.CultureInfo.InvariantCulture),
            int.Parse(m.Groups[2].Value, global::System.Globalization.CultureInfo.InvariantCulture),
            int.Parse(m.Groups[3].Value, global::System.Globalization.CultureInfo.InvariantCulture));
    }

    public static string FormatarSemVerLimpo(string? versao)
    {
        var texto = (versao ?? string.Empty).Trim();
        var m = ReSemVer.Match(texto);
        if (!m.Success)
        {
            return texto.TrimStart('v', 'V');
        }
        var semPrefixo = texto.TrimStart('v', 'V');
        var sufixoIdx = semPrefixo.IndexOf('-');
        var baseNum = $"{int.Parse(m.Groups[1].Value, global::System.Globalization.CultureInfo.InvariantCulture)}.{int.Parse(m.Groups[2].Value, global::System.Globalization.CultureInfo.InvariantCulture)}.{int.Parse(m.Groups[3].Value, global::System.Globalization.CultureInfo.InvariantCulture)}";
        return sufixoIdx > 0 ? $"{baseNum}{semPrefixo[sufixoIdx..]}" : baseNum;
    }

    public static bool VersaoMaisRecente(string? remota, string? atual)
    {
        var remTuple = ParsearSemVer(remota);
        if (remTuple == (0, 0, 0))
        {
            return false;
        }
        var atuTuple = ParsearSemVer(atual);
        if (remTuple != atuTuple)
        {
            return remTuple.CompareTo(atuTuple) > 0;
        }

        // SemVer 2.0: release estável supera pré-release; entre pré-releases compara identificadores.
        var remPre = ExtrairPreRelease(remota);
        var atuPre = ExtrairPreRelease(atual);
        if (string.IsNullOrEmpty(remPre) && string.IsNullOrEmpty(atuPre))
        {
            return false;
        }
        if (string.IsNullOrEmpty(remPre))
        {
            return true;
        }
        if (string.IsNullOrEmpty(atuPre))
        {
            return false;
        }
        return CompararPreRelease(remPre, atuPre) > 0;
    }

    private static string ExtrairPreRelease(string? versao)
    {
        var texto = (versao ?? string.Empty).Trim();
        var semBuild = texto.Split('+', 2)[0];
        var idxHifen = semBuild.IndexOf('-');
        return idxHifen >= 0 && idxHifen + 1 < semBuild.Length ? semBuild[(idxHifen + 1)..] : string.Empty;
    }

    private static int CompararPreRelease(string a, string b)
    {
        var partesA = a.Split('.');
        var partesB = b.Split('.');
        var min = Math.Min(partesA.Length, partesB.Length);
        for (var i = 0; i < min; i++)
        {
            var idA = partesA[i];
            var idB = partesB[i];
            if (string.Equals(idA, idB, StringComparison.Ordinal))
            {
                continue;
            }
            var numA = ulong.TryParse(idA, global::System.Globalization.NumberStyles.None, global::System.Globalization.CultureInfo.InvariantCulture, out var valA);
            var numB = ulong.TryParse(idB, global::System.Globalization.NumberStyles.None, global::System.Globalization.CultureInfo.InvariantCulture, out var valB);
            if (numA && numB)
            {
                return valA.CompareTo(valB);
            }
            if (numA != numB)
            {
                // Identificadores numéricos têm precedência menor que alfanuméricos no SemVer 2.0.
                return numA ? -1 : 1;
            }
            return string.CompareOrdinal(idA, idB);
        }
        return partesA.Length.CompareTo(partesB.Length);
    }

    public static Dictionary<string, string> LerManifestoTradutor(string pastaTradutor)
    {
        var vazio = new Dictionary<string, string>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(pastaTradutor))
        {
            return vazio;
        }
        var caminho = Path.Combine(pastaTradutor, NomeManifestoTradutor);
        if (!File.Exists(caminho))
        {
            return vazio;
        }
        try
        {
            var json = File.ReadAllText(caminho);
            var bruto = JsonSerializer.Deserialize<Dictionary<string, string>>(json);
            return bruto is null ? vazio : new Dictionary<string, string>(bruto, StringComparer.Ordinal);
        }
        catch
        {
            return vazio;
        }
    }

    public static void GravarManifestoTradutor(
        string pastaTradutor,
        string tag,
        string nomeAsset,
        string sha256)
    {
        Directory.CreateDirectory(pastaTradutor);
        var destino = Path.Combine(pastaTradutor, NomeManifestoTradutor);
        var temp = $"{destino}.tmp";
        var payload = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["tag"] = FormatarSemVerLimpo(tag),
            ["asset"] = (nomeAsset ?? string.Empty).Trim(),
            ["sha256"] = (sha256 ?? string.Empty).Trim().ToLowerInvariant(),
        };
        var json = JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(temp, json, global::System.Text.Encoding.UTF8);
        File.Move(temp, destino, overwrite: true);
    }

    public static GithubReleaseAsset? SelecionarAssetAce(IReadOnlyList<GithubReleaseAsset> assets)
        => SelecionarPorPrioridade(
            assets,
            n => n.Contains("ace", StringComparison.OrdinalIgnoreCase)
                 && n.Contains("win64", StringComparison.OrdinalIgnoreCase)
                 && n.EndsWith(".zip", StringComparison.OrdinalIgnoreCase),
            n => n.Contains("ace", StringComparison.OrdinalIgnoreCase)
                 && n.EndsWith(".zip", StringComparison.OrdinalIgnoreCase),
            n => n.EndsWith(".zip", StringComparison.OrdinalIgnoreCase));

    public static GithubReleaseAsset? SelecionarAssetTradutor(IReadOnlyList<GithubReleaseAsset> assets)
        => SelecionarPorPrioridade(
            assets,
            n => string.Equals(n, "tdl-cli.exe", StringComparison.OrdinalIgnoreCase),
            n => string.Equals(n, "tradutorlegendas.exe", StringComparison.OrdinalIgnoreCase),
            n => string.Equals(n, "tradutorlegendas_classico.exe", StringComparison.OrdinalIgnoreCase),
            n => n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase),
            n => n.EndsWith(".zip", StringComparison.OrdinalIgnoreCase));

    public static GithubReleaseAsset? SelecionarAssetMpchc(IReadOnlyList<GithubReleaseAsset> assets)
        => SelecionarPorPrioridade(
            assets,
            n => n.Contains("x64", StringComparison.OrdinalIgnoreCase)
                 && n.EndsWith(".zip", StringComparison.OrdinalIgnoreCase),
            n => n.EndsWith(".zip", StringComparison.OrdinalIgnoreCase));

    private static GithubReleaseAsset? SelecionarPorPrioridade(
        IReadOnlyList<GithubReleaseAsset> assets,
        params Func<string, bool>[] filtros)
    {
        foreach (var filtro in filtros)
        {
            foreach (var asset in assets)
            {
                if (!string.IsNullOrWhiteSpace(asset.DownloadUrl) && filtro(asset.Name))
                {
                    return asset;
                }
            }
        }
        return null;
    }
}
