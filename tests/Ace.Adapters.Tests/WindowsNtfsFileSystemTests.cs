using System.Reflection;
using System.Runtime.InteropServices;
using Ace.Adapters.System;

namespace Ace.Adapters.Tests;

public sealed class WindowsNtfsFileSystemTests : IDisposable
{
    private readonly string _tempDir;

    public WindowsNtfsFileSystemTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"ace_ntfs_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public void CriarHardlinkOuCopiar_CriaHardlinkNtfsComMesmoInodeESha256()
    {
        var fs = new WindowsNtfsFileSystemAdapter();
        var origem = Path.Combine(_tempDir, "temp", "ep01.mkv");
        var destino = Path.Combine(_tempDir, "lib", "Anime", "ep01.mkv");

        fs.GarantirDiretorio(Path.GetDirectoryName(origem)!);
        File.WriteAllBytes(origem, "video-payload-123456"u8.ToArray());

        Assert.True(fs.CriarHardlinkOuCopiar(origem, destino));
        Assert.True(fs.ArquivoExiste(destino));
        Assert.Equal(fs.ObterTamanhoArquivo(origem), fs.ObterTamanhoArquivo(destino));

        var hashOrig = fs.CalcularSha256Arquivo(origem);
        var hashDest = fs.CalcularSha256Arquivo(destino);
        Assert.NotNull(hashOrig);
        Assert.Equal(hashOrig, hashDest);

        if (OperatingSystem.IsWindows())
        {
            Assert.True(fs.ArquivosCompartilhamInode(origem, destino));
            Assert.Equal(fs.ObterChaveInode(origem), fs.ObterChaveInode(destino));

            // Substituição atômica quando destino já existe como cópia separada
            var copia = Path.Combine(_tempDir, "lib", "Anime", "ep01_copia.mkv");
            File.Copy(origem, copia);
            Assert.False(fs.ArquivosCompartilhamInode(origem, copia));
            Assert.True(fs.CriarHardlinkOuCopiar(origem, copia));
            Assert.True(fs.ArquivosCompartilhamInode(origem, copia));
        }
    }

    [Fact]
    public void ByHandleFileInformation_DeveTer52BytesEVolumeSerialNaoZeroEmArquivoReal()
    {
        var structType = typeof(WindowsNtfsFileSystemAdapter)
            .GetNestedType("ByHandleFileInformation", BindingFlags.NonPublic | BindingFlags.Public);
        Assert.NotNull(structType);
        Assert.Equal(52, Marshal.SizeOf(structType!));
        Assert.Equal(28, Marshal.OffsetOf(structType!, "VolumeSerialNumber").ToInt32());

        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var fs = new WindowsNtfsFileSystemAdapter();
        var arqA = Path.Combine(_tempDir, "inode_a.mkv");
        var arqB = Path.Combine(_tempDir, "inode_b.mkv");
        File.WriteAllBytes(arqA, "conteudo-a"u8.ToArray());
        File.WriteAllBytes(arqB, "conteudo-b"u8.ToArray());

        var chaveA = fs.ObterChaveInode(arqA);
        var chaveB = fs.ObterChaveInode(arqB);
        Assert.NotNull(chaveA);
        Assert.NotNull(chaveB);
        Assert.StartsWith("ntfs:", chaveA, StringComparison.Ordinal);
        Assert.DoesNotContain("ntfs:00000000:", chaveA, StringComparison.OrdinalIgnoreCase);
        Assert.NotEqual(chaveA, chaveB);
    }

    [Fact]
    public void CriarHardlinkOuCopiar_ComCaminhoAcimaDe260Caracteres_DeveCriarHardlinkRealSemCopia()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var fs = new WindowsNtfsFileSystemAdapter();
        var segA = new string('a', 95);
        var segB = new string('b', 95);
        var segC = new string('c', 85);
        var pastaOrigem = Path.Combine(_tempDir, "orig", segA, segB, segC);
        var pastaDestino = Path.Combine(_tempDir, "dest", segA, segB, segC);

        var origem = Path.Combine(pastaOrigem, "Episodio_Longo_01_1080p_HEVC.mkv");
        var destino = Path.Combine(pastaDestino, "Episodio_Longo_01_1080p_HEVC.mkv");
        Assert.True(origem.Length > 265, $"Esperado > 265 chars, obtido {origem.Length}");
        Assert.True(destino.Length > 265, $"Esperado > 265 chars, obtido {destino.Length}");

        Directory.CreateDirectory(pastaOrigem);
        File.WriteAllBytes(origem, "video-original-long-path"u8.ToArray());

        Assert.True(fs.CriarHardlinkOuCopiar(origem, destino));
        Assert.True(fs.ArquivosCompartilhamInode(origem, destino));

        // Mutação in-place na origem prova que o destino é o mesmo MFT record e não fallback File.Copy
        using (var stream = new FileStream(origem, FileMode.Open, FileAccess.Write, FileShare.ReadWrite))
        {
            stream.Position = 0;
            stream.WriteByte((byte)'X');
        }
        Assert.Equal((byte)'X', File.ReadAllBytes(destino)[0]);

        // Valida também substituição atômica em caminho > 265 chars quando destino já existe como outro arquivo
        var outraOrigem = Path.Combine(pastaOrigem, "Episodio_Longo_01_Substituto.mkv");
        File.WriteAllBytes(outraOrigem, "Z-substituto-long-path"u8.ToArray());
        Assert.True(fs.CriarHardlinkOuCopiar(outraOrigem, destino));
        Assert.True(fs.ArquivosCompartilhamInode(outraOrigem, destino));
        Assert.Equal((byte)'Z', File.ReadAllBytes(destino)[0]);

        // Verifica prefixação Win32 idempotente (\\?\ para drive local e \\?\UNC\ para UNC) >= 240 chars
        var (linkPrep, origPrep) = WindowsNtfsFileSystemAdapter.PrepararCaminhosHardlinkWin32(destino, origem);
        Assert.StartsWith(@"\\?\", linkPrep, StringComparison.Ordinal);
        Assert.StartsWith(@"\\?\", origPrep, StringComparison.Ordinal);
        Assert.Equal(linkPrep, WindowsNtfsFileSystemAdapter.AplicarPrefixoCaminhoLongoWin32(linkPrep));

        var uncLongo = @"\\servidor\acervo\" + new string('u', 245) + @"\ep01.mkv";
        Assert.StartsWith(@"\\?\UNC\servidor\acervo\", WindowsNtfsFileSystemAdapter.AplicarPrefixoCaminhoLongoWin32(uncLongo), StringComparison.Ordinal);
    }
}
