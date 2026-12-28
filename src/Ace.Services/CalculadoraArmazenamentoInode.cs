using Ace.Ports;

namespace Ace.Services;

/// <summary>Status da tentativa de deduplicação de um arquivo por hardlink NTFS validado via SHA-256.</summary>
internal enum StatusDeduplicacaoHardlink
{
    HardlinkCriado,
    JaHardlink,
    Diferente,
    FalhaHardlink,
}

/// <summary>Helper compartilhado para medição deduplicada por inode e substituição segura por hardlink.</summary>
internal static class CalculadoraArmazenamentoInode
{
    public static string ObterChaveArquivo(IFileSystemPort fs, string caminho) =>
        fs.ObterChaveInode(caminho) ?? $"path:{Path.GetFullPath(caminho)}";

    public static long CalcularBytesUnicos(IFileSystemPort fs, IEnumerable<string> arquivos)
    {
        var vistos = new HashSet<string>(StringComparer.Ordinal);
        long total = 0;
        foreach (var arq in arquivos)
        {
            var chave = ObterChaveArquivo(fs, arq);
            if (vistos.Add(chave))
            {
                total += Math.Max(0, fs.ObterTamanhoArquivo(arq));
            }
        }
        return total;
    }

    public static (long BytesEconomizados, StatusDeduplicacaoHardlink Status) SubstituirPorHardlinkSeIdentico(
        IFileSystemPort fs,
        string origemRaw,
        string destinoBib)
    {
        if (string.Equals(Path.GetFullPath(origemRaw), Path.GetFullPath(destinoBib), StringComparison.OrdinalIgnoreCase))
        {
            return (0, StatusDeduplicacaoHardlink.Diferente);
        }
        if (fs.ArquivosCompartilhamInode(origemRaw, destinoBib))
        {
            return (0, StatusDeduplicacaoHardlink.JaHardlink);
        }

        var tamOrig = fs.ObterTamanhoArquivo(origemRaw);
        var tamDest = fs.ObterTamanhoArquivo(destinoBib);
        if (tamOrig <= 0 || tamOrig != tamDest)
        {
            return (0, StatusDeduplicacaoHardlink.Diferente);
        }

        var hashOrig = fs.CalcularSha256Arquivo(origemRaw);
        var hashDest = fs.CalcularSha256Arquivo(destinoBib);
        if (string.IsNullOrEmpty(hashOrig) || !string.Equals(hashOrig, hashDest, StringComparison.Ordinal))
        {
            return (0, StatusDeduplicacaoHardlink.Diferente);
        }

        if (fs.CriarHardlinkOuCopiar(origemRaw, destinoBib)
            && fs.ArquivosCompartilhamInode(origemRaw, destinoBib))
        {
            return (tamOrig, StatusDeduplicacaoHardlink.HardlinkCriado);
        }
        return (0, StatusDeduplicacaoHardlink.FalhaHardlink);
    }
}
