using System.Diagnostics;
using System.Globalization;
using System.Text;
using Microsoft.Win32;

namespace Ace.Adapters.System;

/// <summary>Configuração automática de WebServer (13579) e retomada no Registro HKCU e .ini portátil do MPC-HC.</summary>
public static class MpchcRegistryConfigurator
{
    public const string SubchaveRegistro = @"Software\MPC-HC\MPC-HC\Settings";

    public static readonly IReadOnlyDictionary<string, int> ValoresWebServer = new Dictionary<string, int>(StringComparer.Ordinal)
    {
        ["EnableWebServer"] = 1,
        ["WebServerPort"] = 13579,
        ["WebServerLocalhostOnly"] = 1,
        ["RememberFilePos"] = 1,
    };

    public static bool MpchcEmExecucao(Func<IEnumerable<string>>? listadorProcessos = null)
    {
        if (listadorProcessos is not null)
        {
            try
            {
                return listadorProcessos().Any(n =>
                    n.Contains("mpc-hc64", StringComparison.OrdinalIgnoreCase)
                    || n.Contains("mpc-hc", StringComparison.OrdinalIgnoreCase));
            }
            catch
            {
                return false;
            }
        }

        string[] alvos = ["mpc-hc64", "mpc-hc"];
        foreach (var nome in alvos)
        {
            Process[] processos = [];
            try
            {
                processos = Process.GetProcessesByName(nome);
                if (processos.Length > 0)
                {
                    return true;
                }
            }
            catch
            {
                // Ignora erro ao enumerar processos no SO.
            }
            finally
            {
                foreach (var p in processos)
                {
                    try { p.Dispose(); } catch { }
                }
            }
        }
        return false;
    }

    public static bool GarantirWebServerRegistroHkcu(
        Action<string, IReadOnlyDictionary<string, int>>? gravadorCustom = null,
        Func<bool>? emExecucaoCustom = null)
    {
        if (!OperatingSystem.IsWindows() && gravadorCustom is null)
        {
            return false;
        }
        var emExecucao = emExecucaoCustom is not null ? emExecucaoCustom() : MpchcEmExecucao();
        if (emExecucao)
        {
            return false;
        }

        try
        {
            if (gravadorCustom is not null)
            {
                gravadorCustom(SubchaveRegistro, ValoresWebServer);
                return true;
            }

            if (OperatingSystem.IsWindows())
            {
                using var key = Registry.CurrentUser.CreateSubKey(SubchaveRegistro, writable: true);
                if (key is null)
                {
                    return false;
                }
                foreach (var (nome, valor) in ValoresWebServer)
                {
                    key.SetValue(nome, valor, RegistryValueKind.DWord);
                }
                return true;
            }
            return false;
        }
        catch
        {
            return false;
        }
    }

    public static void GarantirConfigIniPortatil(string pastaMpchc, Func<bool>? emExecucaoCustom = null)
    {
        if (string.IsNullOrWhiteSpace(pastaMpchc))
        {
            return;
        }
        var emExecucao = emExecucaoCustom is not null ? emExecucaoCustom() : MpchcEmExecucao();
        if (emExecucao)
        {
            return;
        }

        Directory.CreateDirectory(pastaMpchc);
        var ini64 = Path.Combine(pastaMpchc, "mpc-hc64.ini");
        var ini32 = Path.Combine(pastaMpchc, "mpc-hc.ini");
        var alvos = new List<string>();
        if (File.Exists(ini64)) { alvos.Add(ini64); }
        if (File.Exists(ini32)) { alvos.Add(ini32); }
        if (alvos.Count == 0) { alvos.Add(ini64); }

        foreach (var caminho in alvos)
        {
            AtualizarIniMpchc(caminho);
        }
    }

    private static void AtualizarIniMpchc(string caminhoIni)
    {
        var linhas = LerLinhasComEncoding(caminhoIni);
        var obrigatorias = ValoresWebServer.ToDictionary(
            kv => kv.Key,
            kv => kv.Value.ToString(CultureInfo.InvariantCulture),
            StringComparer.OrdinalIgnoreCase);

        var gravadas = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var saida = new List<string>(linhas.Count + 6);
        var emSettings = false;
        var encontrouSettings = false;

        foreach (var linha in linhas)
        {
            var limpa = linha.Trim();
            if (limpa.StartsWith('[') && limpa.EndsWith(']'))
            {
                if (emSettings)
                {
                    AcrescentarFaltantes(saida, obrigatorias, gravadas);
                }
                emSettings = string.Equals(limpa, "[Settings]", StringComparison.OrdinalIgnoreCase);
                encontrouSettings |= emSettings;
                saida.Add(linha);
                continue;
            }

            if (emSettings && limpa.Contains('=') && !limpa.StartsWith(';') && !limpa.StartsWith('#'))
            {
                var chave = limpa.Split('=', 2)[0].Trim();
                if (obrigatorias.TryGetValue(chave, out var novoVal))
                {
                    gravadas.Add(chave);
                    saida.Add($"{chave}={novoVal}");
                    continue;
                }
            }
            saida.Add(linha);
        }

        if (!encontrouSettings)
        {
            saida.Add("[Settings]");
        }
        AcrescentarFaltantes(saida, obrigatorias, gravadas);

        // Padrão Win32 WritePrivateProfileStringW / MPC-HC: UTF-16 LE com BOM, escrita atômica.
        var tmp = $"{caminhoIni}.{Guid.NewGuid():N}.tmp";
        File.WriteAllLines(tmp, saida, new UnicodeEncoding(bigEndian: false, byteOrderMark: true));
        File.Move(tmp, caminhoIni, overwrite: true);
    }

    private static void AcrescentarFaltantes(
        List<string> saida,
        IReadOnlyDictionary<string, string> obrigatorias,
        HashSet<string> gravadas)
    {
        foreach (var (ch, val) in obrigatorias)
        {
            if (gravadas.Add(ch))
            {
                saida.Add($"{ch}={val}");
            }
        }
    }

    private static List<string> LerLinhasComEncoding(string caminho)
    {
        if (!File.Exists(caminho))
        {
            return [];
        }
        try
        {
            var bytes = File.ReadAllBytes(caminho);
            if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            {
                var textoUtf16 = Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
                return [.. textoUtf16.Split(["\r\n", "\n"], StringSplitOptions.None)];
            }
            if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            {
                var textoUtf8Bom = Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
                return [.. textoUtf8Bom.Split(["\r\n", "\n"], StringSplitOptions.None)];
            }

            var textoUtf8 = Encoding.UTF8.GetString(bytes);
            if (!textoUtf8.Contains('\0'))
            {
                return [.. textoUtf8.Split(["\r\n", "\n"], StringSplitOptions.None)];
            }
            var textoLatin = Encoding.Latin1.GetString(bytes);
            return [.. textoLatin.Split(["\r\n", "\n"], StringSplitOptions.None)];
        }
        catch
        {
            return [];
        }
    }
}
