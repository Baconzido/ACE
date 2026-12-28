using Ace.Adapters.Integrations;
using Ace.Adapters.System;
using Ace.Domain;
using Ace.Ports;

namespace Ace.Desktop.Infra;

/// <summary>Provisionamento portátil em bin/ (fail-closed SHA-256) e via Winget para ferramentas sidecar.</summary>
public sealed class SidecarToolInstaller : IToolInstallerPort
{
    private readonly DetectorFerramentas _detector;
    private readonly GithubReleaseAdapter _github;
    private readonly WingetCliAdapter _winget;

    public SidecarToolInstaller(
        DetectorFerramentas detector,
        GithubReleaseAdapter github,
        WingetCliAdapter winget)
    {
        _detector = detector ?? throw new ArgumentNullException(nameof(detector));
        _github = github ?? throw new ArgumentNullException(nameof(github));
        _winget = winget ?? throw new ArgumentNullException(nameof(winget));
    }

    public string WingetIdMpchc => WingetCliAdapter.WingetIdMpchc;
    public string WingetIdQBittorrent => WingetCliAdapter.WingetIdQBittorrent;
    public string WingetIdMkvToolNix => WingetCliAdapter.WingetIdMkvToolNix;

    public async Task<bool> InstalarViaWingetAsync(string pacoteId, CancellationToken ct = default)
    {
        var ok = await _winget.InstalarViaWingetAsync(pacoteId, ct).ConfigureAwait(false);
        if (ok && string.Equals(pacoteId, WingetIdMpchc, StringComparison.OrdinalIgnoreCase))
        {
            ConfigurarWebServerMpchcSistema();
        }
        return ok;
    }

    public bool ConfigurarWebServerMpchcSistema()
        => MpchcRegistryConfigurator.GarantirWebServerRegistroHkcu();

    public async Task<string> BaixarTradutorAsync(
        Action<double, string>? aoProgredir = null,
        CancellationToken ct = default)
    {
        var pastaDestino = _detector.PastaPortatil(DetectorFerramentas.PastaTradutor);
        var release = await _github.ObterUltimaReleaseAsync(InfoVersao.UrlApiTradutorReleases, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Nenhuma release encontrada para TradutorDeLegendas.");
        var asset = SemVerHelper.SelecionarAssetTradutor(release.Assets)
            ?? throw new InvalidOperationException("Nenhum asset compatível encontrado na release do Tradutor.");
        var shaEsperado = ExigirSha256Verificavel(
            await _github.ResolverSha256AssetAsync(release, asset, ct).ConfigureAwait(false),
            "TradutorDeLegendas",
            "bin/tradutor",
            possuiWinget: false);

        if (asset.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            await BaixarEExtrairZipVerificadoAsync(asset, shaEsperado, pastaDestino, preservarIni: false, aoProgredir, ct)
                .ConfigureAwait(false);
        }
        else
        {
            var nomeDestino = asset.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                ? "TradutorLegendas.exe"
                : Path.GetFileName(asset.Name);
            await BaixarBinarioAvulsoVerificadoAsync(asset, shaEsperado, pastaDestino, nomeDestino, aoProgredir, ct)
                .ConfigureAwait(false);
        }

        var det = _detector.DetectarTradutor();
        if (det.Encontrado && File.Exists(det.Caminho))
        {
            SemVerHelper.GravarManifestoTradutor(pastaDestino, release.TagName, asset.Name, shaEsperado);
        }
        return det.Caminho;
    }

    public async Task<string> BaixarMpchcPortatilAsync(
        Action<double, string>? aoProgredir = null,
        CancellationToken ct = default)
    {
        var pastaDestino = _detector.PastaPortatil(DetectorFerramentas.PastaMpchc);
        var release = await _github.ObterUltimaReleaseAsync(InfoVersao.UrlApiMpchcReleases, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Nenhuma release encontrada para MPC-HC.");
        var asset = SemVerHelper.SelecionarAssetMpchc(release.Assets)
            ?? throw new InvalidOperationException("Nenhum pacote portátil x64 encontrado para MPC-HC.");
        var shaEsperado = ExigirSha256Verificavel(
            await _github.ResolverSha256AssetAsync(release, asset, ct).ConfigureAwait(false),
            "MPC-HC",
            "bin/mpc-hc",
            possuiWinget: true);

        await BaixarEExtrairZipVerificadoAsync(asset, shaEsperado, pastaDestino, preservarIni: true, aoProgredir, ct)
            .ConfigureAwait(false);
        MpchcRegistryConfigurator.GarantirConfigIniPortatil(pastaDestino);
        return _detector.DetectarMpchc().Caminho;
    }

    private async Task BaixarBinarioAvulsoVerificadoAsync(
        GithubReleaseAsset asset,
        string shaEsperado,
        string pastaDestino,
        string nomeDestino,
        Action<double, string>? aoProgredir,
        CancellationToken ct)
    {
        var stagingDir = Directory.CreateTempSubdirectory("ace_sidecar_stg_").FullName;
        var stagingLegacy = Path.Combine(pastaDestino, $"{nomeDestino}.staging");
        try
        {
            var stagingExe = Path.Combine(stagingDir, nomeDestino);
            await _github.BaixarArquivoSeguroAsync(asset.DownloadUrl, stagingExe, aoProgredir, ct).ConfigureAwait(false);
            ValidarSha256Obrigatorio(stagingExe, shaEsperado, asset.Name, possuiWinget: false);

            Directory.CreateDirectory(pastaDestino);
            var destExe = Path.Combine(pastaDestino, nomeDestino);
            File.Move(stagingExe, destExe, overwrite: true);
        }
        finally
        {
            LimparCaminhoTemporario(stagingDir, ehDiretorio: true);
            LimparCaminhoTemporario(stagingLegacy, ehDiretorio: false);
            LimparCaminhoTemporario($"{stagingLegacy}.part", ehDiretorio: false);
        }
    }

    private async Task BaixarEExtrairZipVerificadoAsync(
        GithubReleaseAsset asset,
        string shaEsperado,
        string pastaDestino,
        bool preservarIni,
        Action<double, string>? aoProgredir,
        CancellationToken ct)
    {
        var tmpDir = Directory.CreateTempSubdirectory("ace_tool_").FullName;
        try
        {
            var caminhoZip = Path.Combine(tmpDir, Path.GetFileName(asset.Name));
            await _github.BaixarArquivoSeguroAsync(asset.DownloadUrl, caminhoZip, aoProgredir, ct).ConfigureAwait(false);
            ValidarSha256Obrigatorio(caminhoZip, shaEsperado, asset.Name, possuiWinget: preservarIni);

            var pastaExt = Path.Combine(tmpDir, "extraido");
            GithubReleaseAdapter.ExtrairZipSeguro(caminhoZip, pastaExt);
            var origem = AchatarSeSubpastaUnica(pastaExt);
            Directory.CreateDirectory(pastaDestino);
            CopiarPreservandoInis(origem, pastaDestino, preservarIni);
        }
        finally
        {
            LimparCaminhoTemporario(tmpDir, ehDiretorio: true);
        }
    }

    private static string ExigirSha256Verificavel(
        string? shaResolvido,
        string nomeFerramenta,
        string subpastaBin,
        bool possuiWinget)
    {
        var normalizado = GithubReleaseAdapter.NormalizarSha256Hex(shaResolvido);
        if (normalizado is not null)
        {
            return normalizado;
        }
        var alternativa = possuiWinget
            ? $"Instale via winget ou coloque o binário verificado manualmente em {subpastaBin}."
            : $"Coloque o binário verificado manualmente em {subpastaBin}.";
        throw new InvalidOperationException(
            $"Instalação automática de {nomeFerramenta} bloqueada por segurança: hash SHA-256 ausente na release remota. {alternativa}");
    }

    private static void ValidarSha256Obrigatorio(
        string caminho,
        string shaEsperado,
        string nomeAsset,
        bool possuiWinget)
    {
        if (GithubReleaseAdapter.VerificarSha256(caminho, shaEsperado))
        {
            return;
        }
        LimparCaminhoTemporario(caminho, ehDiretorio: false);
        var alternativa = possuiWinget
            ? "Instale via winget ou coloque o binário verificado manualmente em bin/."
            : "Coloque o binário verificado manualmente em bin/.";
        throw new InvalidOperationException(
            $"Falha na verificação criptográfica SHA-256 para '{nomeAsset}'. O arquivo baixado foi descartado. {alternativa}");
    }

    private static void LimparCaminhoTemporario(string caminho, bool ehDiretorio)
    {
        try
        {
            if (ehDiretorio && Directory.Exists(caminho)) { Directory.Delete(caminho, recursive: true); }
            else if (!ehDiretorio && File.Exists(caminho)) { File.Delete(caminho); }
        }
        catch { /* Limpeza defensiva de staging temporário. */ }
    }

    private static string AchatarSeSubpastaUnica(string pasta)
    {
        var arquivos = Directory.GetFiles(pasta);
        var dirs = Directory.GetDirectories(pasta);
        return arquivos.Length == 0 && dirs.Length == 1 ? dirs[0] : pasta;
    }

    private static void CopiarPreservandoInis(string origem, string destino, bool preservarIni)
    {
        foreach (var dir in Directory.GetDirectories(origem, "*", SearchOption.AllDirectories))
        {
            Directory.CreateDirectory(Path.Combine(destino, Path.GetRelativePath(origem, dir)));
        }
        foreach (var arq in Directory.GetFiles(origem, "*", SearchOption.AllDirectories))
        {
            var alvo = Path.Combine(destino, Path.GetRelativePath(origem, arq));
            if (preservarIni && alvo.EndsWith(".ini", StringComparison.OrdinalIgnoreCase) && File.Exists(alvo))
            {
                continue;
            }
            var pai = Path.GetDirectoryName(alvo);
            if (!string.IsNullOrEmpty(pai)) { Directory.CreateDirectory(pai); }
            File.Copy(arq, alvo, overwrite: true);
        }
    }
}
