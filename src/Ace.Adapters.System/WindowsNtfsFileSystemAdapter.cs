using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Ace.Ports;
using Microsoft.Win32.SafeHandles;

namespace Ace.Adapters.System;

/// <summary>Implementação Windows/NTFS de IFileSystemPort com hardlinks atômicos e inspeção de inode.</summary>
public sealed class WindowsNtfsFileSystemAdapter : IFileSystemPort
{
    public const int TamanhoEsperadoByHandleFileInfo = 52;
    public const int OffsetEsperadoVolumeSerialNumber = 28;
    public const int LimiarCaminhoLongoWin32 = 240;

    public static (int SizeBytes, int VolumeSerialOffset) ObterLayoutByHandleFileInformation() =>
    (
        Marshal.SizeOf<ByHandleFileInformation>(),
        Marshal.OffsetOf<ByHandleFileInformation>(nameof(ByHandleFileInformation.VolumeSerialNumber)).ToInt32()
    );

    public static string AplicarPrefixoCaminhoLongoWin32(string caminhoAbsoluto)
    {
        if (caminhoAbsoluto.StartsWith(@"\\?\", StringComparison.Ordinal))
        {
            return caminhoAbsoluto;
        }
        if (caminhoAbsoluto.StartsWith(@"\\", StringComparison.Ordinal))
        {
            return $@"\\?\UNC\{caminhoAbsoluto[2..]}";
        }
        return $@"\\?\{caminhoAbsoluto}";
    }

    public static (string CaminhoLink, string CaminhoExistente) PrepararCaminhosHardlinkWin32(
        string caminhoLink,
        string caminhoExistente)
    {
        var linkFull = Path.GetFullPath(caminhoLink);
        var existenteFull = Path.GetFullPath(caminhoExistente);
        if (linkFull.Length >= LimiarCaminhoLongoWin32 || existenteFull.Length >= LimiarCaminhoLongoWin32)
        {
            return (AplicarPrefixoCaminhoLongoWin32(linkFull), AplicarPrefixoCaminhoLongoWin32(existenteFull));
        }
        return (linkFull, existenteFull);
    }

    public bool ArquivoExiste(string caminho) =>
        !string.IsNullOrWhiteSpace(caminho) && File.Exists(caminho);

    public bool DiretorioExiste(string caminho) =>
        !string.IsNullOrWhiteSpace(caminho) && Directory.Exists(caminho);

    public void GarantirDiretorio(string caminho)
    {
        if (!string.IsNullOrWhiteSpace(caminho))
        {
            Directory.CreateDirectory(caminho);
        }
    }

    public long ObterTamanhoArquivo(string caminho) =>
        File.Exists(caminho) ? new FileInfo(caminho).Length : 0L;

    public long ObterEspacoLivreBytes(string caminho)
    {
        var raiz = Path.GetPathRoot(Path.GetFullPath(caminho));
        if (string.IsNullOrEmpty(raiz))
        {
            return 0L;
        }
        try
        {
            return new DriveInfo(raiz).AvailableFreeSpace;
        }
        catch
        {
            return 0L;
        }
    }

    public bool CriarHardlinkOuCopiar(string origem, string destino)
    {
        if (!File.Exists(origem))
        {
            return false;
        }

        var origAbs = Path.GetFullPath(origem);
        var destAbs = Path.GetFullPath(destino);
        var pastaDest = Path.GetDirectoryName(destAbs);
        if (!string.IsNullOrEmpty(pastaDest))
        {
            Directory.CreateDirectory(pastaDest);
        }

        if (string.Equals(origAbs, destAbs, StringComparison.OrdinalIgnoreCase))
        {
            return ObterTamanhoArquivo(destAbs) > 0;
        }

        if (File.Exists(destAbs) && ArquivosCompartilhamInode(origAbs, destAbs))
        {
            return ObterTamanhoArquivo(destAbs) > 0;
        }

        if (TentarCriarHardlinkAtomico(origAbs, destAbs))
        {
            return ObterTamanhoArquivo(destAbs) > 0;
        }

        try
        {
            File.Copy(origAbs, destAbs, overwrite: true);
            return ObterTamanhoArquivo(destAbs) > 0;
        }
        catch
        {
            return false;
        }
    }

    public void MoverArquivo(string origem, string destino, bool overwrite = true) =>
        File.Move(origem, destino, overwrite);

    public void RemoverArquivo(string caminho)
    {
        if (File.Exists(caminho))
        {
            File.Delete(caminho);
        }
    }

    public bool DiretorioEstaVazio(string caminho) =>
        Directory.Exists(caminho) && !Directory.EnumerateFileSystemEntries(caminho).Any();

    public void RemoverDiretorio(string caminho)
    {
        if (Directory.Exists(caminho))
        {
            Directory.Delete(caminho, recursive: false);
        }
    }

    public string? ObterChaveInode(string caminho)
    {
        if (string.IsNullOrWhiteSpace(caminho) || !File.Exists(caminho))
        {
            return null;
        }

        if (OperatingSystem.IsWindows())
        {
            try
            {
                using var handle = File.OpenHandle(
                    caminho,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete);
                if (GetFileInformationByHandle(handle, out var info))
                {
                    var fileIndex = ((ulong)info.FileIndexHigh << 32) | info.FileIndexLow;
                    return $"ntfs:{info.VolumeSerialNumber:X8}:{fileIndex:X16}";
                }
            }
            catch
            {
                // Fallback para caminho normalizado se o handle não puder ser aberto.
            }
        }

        return $"path:{Path.GetFullPath(caminho).ToLowerInvariant()}";
    }

    public bool ArquivosCompartilhamInode(string caminhoA, string caminhoB)
    {
        var a = ObterChaveInode(caminhoA);
        var b = ObterChaveInode(caminhoB);
        return !string.IsNullOrEmpty(a)
            && a.StartsWith("ntfs:", StringComparison.Ordinal)
            && string.Equals(a, b, StringComparison.Ordinal);
    }

    public string? CalcularSha256Arquivo(string caminho)
    {
        if (string.IsNullOrWhiteSpace(caminho) || !File.Exists(caminho))
        {
            return null;
        }
        try
        {
            using var stream = File.OpenRead(caminho);
            return Convert.ToHexStringLower(SHA256.HashData(stream));
        }
        catch
        {
            return null;
        }
    }

    public IReadOnlyList<string> ListarArquivosRecursivo(string raiz)
    {
        if (string.IsNullOrWhiteSpace(raiz) || !Directory.Exists(raiz))
        {
            return [];
        }
        try
        {
            return Directory.EnumerateFiles(
                    raiz,
                    "*",
                    new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true })
                .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        catch
        {
            return [];
        }
    }

    public IReadOnlyList<string> ListarSubdiretoriosRecursivo(string raiz)
    {
        if (string.IsNullOrWhiteSpace(raiz) || !Directory.Exists(raiz))
        {
            return [];
        }
        try
        {
            return Directory.EnumerateDirectories(
                    raiz,
                    "*",
                    new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true })
                .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        catch
        {
            return [];
        }
    }

    private static bool TentarCriarHardlinkAtomico(string origAbs, string destAbs)
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        var origFull = Path.GetFullPath(origAbs);
        var destFull = Path.GetFullPath(destAbs);
        string? tmpLink = null;
        try
        {
            if (!File.Exists(destFull))
            {
                var (destWin32, origWin32) = PrepararCaminhosHardlinkWin32(destFull, origFull);
                return CreateHardLinkW(destWin32, origWin32, IntPtr.Zero);
            }

            var pastaDest = Path.GetDirectoryName(destFull) ?? ".";
            tmpLink = Path.Combine(pastaDest, $".ace_{Environment.ProcessId}_{Guid.NewGuid():N}.hl.tmp");
            var (tmpWin32, origTmpWin32) = PrepararCaminhosHardlinkWin32(tmpLink, origFull);
            if (!CreateHardLinkW(tmpWin32, origTmpWin32, IntPtr.Zero))
            {
                return false;
            }
            File.Move(tmpLink, destFull, overwrite: true);
            return true;
        }
        catch
        {
            if (!string.IsNullOrEmpty(tmpLink) && File.Exists(tmpLink))
            {
                try
                {
                    File.Delete(tmpLink);
                }
                catch
                {
                    // Ignora falha na limpeza de link temporário.
                }
            }
            return false;
        }
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateHardLinkW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLinkW(
        string lpFileName,
        string lpExistingFileName,
        IntPtr lpSecurityAttributes);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(
        SafeFileHandle hFile,
        out ByHandleFileInformation lpFileInformation);

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct Win32FileTime
    {
        public readonly uint LowDateTime;
        public readonly uint HighDateTime;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ByHandleFileInformation
    {
        public uint FileAttributes;
        public Win32FileTime CreationTime;
        public Win32FileTime LastAccessTime;
        public Win32FileTime LastWriteTime;
        public uint VolumeSerialNumber;
        public uint FileSizeHigh;
        public uint FileSizeLow;
        public uint NumberOfLinks;
        public uint FileIndexHigh;
        public uint FileIndexLow;
    }
}
