using System.Diagnostics;
using System.Globalization;
using System.Text;
using Ace.Ports;

namespace Ace.Adapters.System;

/// <summary>Staging e substituição atômica --onedir com backup .bak, rollback e preservação de dados do usuário.</summary>
public static class OnedirUpdateHelper
{
    public const string PastaBackup = ".ace_backup_update";
    public const string NomeArquivoItensProtegidos = "itens_protegidos.txt";

    public static readonly IReadOnlySet<string> ItensProtegidosUsuario = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".env",
        "preferencias.json",
        "ace.db",
        "ace.db-wal",
        "ace.db-shm",
        "ace.db-journal",
        "omnime.db",
        "omnime.db-wal",
        "omnime.db-shm",
        "omnime.db-journal",
        "Biblioteca",
        "cache_capas",
        "logs",
        "bin",
        "qbittorrent_profile",
        "_temp_downloads",
        "unins000.exe",
        "unins000.dat",
        "unins000.msg",
        PastaBackup,
    };

    private static readonly string[] SufixosBinariosApp = [".dll", ".pdb", ".deps.json", ".runtimeconfig.json"];

    private const string ScriptSubstituicaoEstaticoPs1 = """
param(
    [Parameter(Mandatory=$true)][string]$AppDir,
    [Parameter(Mandatory=$true)][string]$StagingDir,
    [int]$WaitPid = 0,
    [Parameter(Mandatory=$true)][string]$ExePath,
    [string]$ProtectedListFile = "",
    [string]$SourceDir = "",
    [switch]$NoRelaunch
)
$ErrorActionPreference = 'Stop'
$targetPid = $WaitPid
if ($targetPid -gt 0) {
  for ($i = 0; $i -lt 30; $i++) {
    if (-not (Get-Process -Id $targetPid -ErrorAction SilentlyContinue)) { break }
    Start-Sleep -Seconds 1
  }
  if (Get-Process -Id $targetPid -ErrorAction SilentlyContinue) {
    Write-Error 'Processo do ACE nao encerrou dentro do tempo limite.'
    exit 1
  }
}
$srcDir = if ([string]::IsNullOrWhiteSpace($SourceDir)) { Join-Path $StagingDir 'extraido' } else { $SourceDir }
if (-not (Test-Path -LiteralPath (Join-Path $srcDir 'ACE.exe'))) {
  $sub = @(Get-ChildItem -LiteralPath $srcDir -Directory -Force -ErrorAction SilentlyContinue)
  if ($sub.Count -eq 1 -and (Test-Path -LiteralPath (Join-Path $sub[0].FullName 'ACE.exe'))) {
    $srcDir = $sub[0].FullName
  }
}
$backupDir = Join-Path $AppDir '.ace_backup_update'
$protegidos = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::OrdinalIgnoreCase)
foreach ($fixo in @('.env','preferencias.json','ace.db','ace.db-wal','ace.db-shm','ace.db-journal','omnime.db','omnime.db-wal','omnime.db-shm','omnime.db-journal','Biblioteca','cache_capas','logs','bin','qbittorrent_profile','_temp_downloads','unins000.exe','unins000.dat','unins000.msg','.ace_backup_update')) {
  [void]$protegidos.Add($fixo)
}
if (-not [string]::IsNullOrWhiteSpace($ProtectedListFile) -and (Test-Path -LiteralPath $ProtectedListFile)) {
  foreach ($linha in (Get-Content -LiteralPath $ProtectedListFile -Encoding UTF8)) {
    $item = $linha.Trim()
    if ($item.Length -gt 0) { [void]$protegidos.Add($item) }
  }
}
function Test-ItemProtegido([string]$nome) {
  return $protegidos.Contains($nome) -or $nome.EndsWith('_temp_downloads', [System.StringComparison]::OrdinalIgnoreCase) -or ($nome -match '^unins\d*\.(exe|dat|msg)$')
}
if (-not (Test-Path -LiteralPath (Join-Path $srcDir 'ACE.exe'))) {
  Write-Error 'Pacote de atualizacao sem ACE.exe.' -ErrorAction Continue
  exit 1
}
$itensPacote = @(Get-ChildItem -LiteralPath $srcDir -Force | Where-Object { -not (Test-ItemProtegido $_.Name) })
$nomesPacote = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::OrdinalIgnoreCase)
foreach ($item in $itensPacote) { [void]$nomesPacote.Add($item.Name) }
# So saem da pasta do ACE os itens que o pacote repoe e os binarios antigos do proprio app.
function Test-ItemSubstituivel($item) {
  if (Test-ItemProtegido $item.Name) { return $false }
  return $nomesPacote.Contains($item.Name) -or (-not $item.PSIsContainer -and $item.Name -match '\.(dll|pdb|deps\.json|runtimeconfig\.json)$')
}
if (Test-Path -LiteralPath $backupDir) {
  # Backup residual pode guardar a unica copia de um item: recupera antes de descartar.
  foreach ($item in @(Get-ChildItem -LiteralPath $backupDir -Force)) {
    $destino = Join-Path $AppDir $item.Name
    if (-not (Test-Path -LiteralPath $destino)) {
      Move-Item -LiteralPath $item.FullName -Destination $destino -Force
    }
  }
  Remove-Item -LiteralPath $backupDir -Recurse -Force
}
[System.IO.Directory]::CreateDirectory($backupDir) | Out-Null
$instalados = New-Object 'System.Collections.Generic.List[string]'
try {
  foreach ($item in @(Get-ChildItem -LiteralPath $AppDir -Force | Where-Object { Test-ItemSubstituivel $_ })) {
    Move-Item -LiteralPath $item.FullName -Destination (Join-Path $backupDir $item.Name) -Force
  }
  foreach ($item in $itensPacote) {
    $instalados.Add($item.Name)
    Copy-Item -LiteralPath $item.FullName -Destination (Join-Path $AppDir $item.Name) -Recurse -Force
  }
} catch {
  # Desfaz somente o que esta execucao instalou e devolve somente o que ela moveu.
  foreach ($nome in $instalados) {
    Remove-Item -LiteralPath (Join-Path $AppDir $nome) -Recurse -Force -ErrorAction SilentlyContinue
  }
  $restaurouTudo = $true
  foreach ($item in @(Get-ChildItem -LiteralPath $backupDir -Force)) {
    $destino = Join-Path $AppDir $item.Name
    try {
      if (Test-Path -LiteralPath $destino) { throw "Destino ocupado: $destino" }
      Move-Item -LiteralPath $item.FullName -Destination $destino -Force
    } catch {
      $restaurouTudo = $false
    }
  }
  if ($restaurouTudo) {
    Remove-Item -LiteralPath $backupDir -Recurse -Force -ErrorAction SilentlyContinue
  }
  exit 1
}
Remove-Item -LiteralPath $backupDir -Recurse -Force -ErrorAction SilentlyContinue
if (-not $NoRelaunch -and (Test-Path -LiteralPath $ExePath)) {
  Start-Process -FilePath $ExePath -WorkingDirectory $AppDir
}
if (Test-Path -LiteralPath $StagingDir) {
  Remove-Item -LiteralPath $StagingDir -Recurse -Force -ErrorAction SilentlyContinue
}
""";

    public static IReadOnlyList<string> ExtrairCaminhosDadosConfiguracao(ConfiguracaoSistema? cfg)
    {
        if (cfg is null)
        {
            return [];
        }
        return new[]
        {
            cfg.LibraryDir,
            cfg.TempDownloadsDir,
            cfg.DbPath,
            cfg.QbProfileDir,
            cfg.CapasDir,
            cfg.LogDir,
        }
        .Where(c => !string.IsNullOrWhiteSpace(c))
        .Select(c => c!.Trim())
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToArray();
    }

    public static HashSet<string> ResolverItensProtegidos(
        string diretorioApp,
        IEnumerable<string?>? caminhosDadosUsuario = null)
    {
        var protegidos = new HashSet<string>(ItensProtegidosUsuario, StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(diretorioApp) || caminhosDadosUsuario is null)
        {
            return protegidos;
        }

        var appFull = Path.GetFullPath(diretorioApp)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var appPrefix = appFull + Path.DirectorySeparatorChar;

        foreach (var caminho in caminhosDadosUsuario)
        {
            if (string.IsNullOrWhiteSpace(caminho))
            {
                continue;
            }
            string alvoFull;
            try
            {
                alvoFull = Path.GetFullPath(caminho.Trim())
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            }
            catch
            {
                continue;
            }

            if (!alvoFull.StartsWith(appPrefix, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var rel = alvoFull[appPrefix.Length..];
            var segmentos = rel.Split(
                [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
                StringSplitOptions.RemoveEmptyEntries);
            if (segmentos.Length == 0 || string.IsNullOrWhiteSpace(segmentos[0]))
            {
                continue;
            }

            var primeiro = segmentos[0];
            protegidos.Add(primeiro);
            if (segmentos.Length == 1 && primeiro.Contains(".db", StringComparison.OrdinalIgnoreCase))
            {
                protegidos.Add($"{primeiro}-wal");
                protegidos.Add($"{primeiro}-shm");
                protegidos.Add($"{primeiro}-journal");
            }
        }

        return protegidos;
    }

    public static bool EhItemProtegido(string nome, IReadOnlySet<string>? conjuntoProtegido = null)
        => (conjuntoProtegido?.Contains(nome) ?? false)
           || ItensProtegidosUsuario.Contains(nome)
           || nome.EndsWith("_temp_downloads", StringComparison.OrdinalIgnoreCase)
           || EhArquivoDesinstaladorInno(nome);

    private static bool EhArquivoDesinstaladorInno(string nome)
        => nome.StartsWith("unins", StringComparison.OrdinalIgnoreCase)
           && (nome.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
               || nome.EndsWith(".dat", StringComparison.OrdinalIgnoreCase)
               || nome.EndsWith(".msg", StringComparison.OrdinalIgnoreCase));

    public static bool VerificarPermissaoEscrita(string diretorio)
    {
        if (string.IsNullOrWhiteSpace(diretorio) || !Directory.Exists(diretorio))
        {
            return false;
        }
        var sentinela = Path.Combine(diretorio, $".ace_write_test_{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(sentinela, "ok");
            File.Delete(sentinela);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static string AchatarPastaUnicaExtracao(string pastaRaiz)
    {
        if (File.Exists(Path.Combine(pastaRaiz, "ACE.exe")))
        {
            return pastaRaiz;
        }
        var subpastas = Directory.GetDirectories(pastaRaiz);
        if (subpastas.Length == 1 && File.Exists(Path.Combine(subpastas[0], "ACE.exe")))
        {
            return subpastas[0];
        }
        return pastaRaiz;
    }

    public static bool ValidarEstruturaPacoteExtraido(string pastaExtraida)
        => !string.IsNullOrWhiteSpace(pastaExtraida)
           && Directory.Exists(pastaExtraida)
           && File.Exists(Path.Combine(pastaExtraida, "ACE.exe"));

    public static void AplicarSubstituicaoDiretaComRollback(
        string diretorioApp,
        string diretorioExtraido,
        Func<string, string, bool>? copiadorCustom = null,
        IEnumerable<string?>? caminhosDadosUsuario = null)
    {
        var appDir = Path.GetFullPath(diretorioApp);
        var srcDir = Path.GetFullPath(diretorioExtraido);
        var backupDir = Path.Combine(appDir, PastaBackup);
        var protegidos = ResolverItensProtegidos(appDir, caminhosDadosUsuario);

        if (!ValidarEstruturaPacoteExtraido(srcDir))
        {
            throw new InvalidOperationException("Pacote de atualização sem ACE.exe.");
        }

        var itensPacote = Directory.GetFileSystemEntries(srcDir)
            .Where(e => !EhItemProtegido(Path.GetFileName(e), protegidos))
            .ToArray();
        var nomesPacote = itensPacote
            .Select(e => Path.GetFileName(e))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        RecuperarBackupResidual(appDir, backupDir);
        Directory.CreateDirectory(backupDir);

        var instalados = new List<string>();
        try
        {
            foreach (var entry in Directory.GetFileSystemEntries(appDir))
            {
                if (EhItemSubstituivel(entry, nomesPacote, protegidos))
                {
                    MoverItem(entry, Path.Combine(backupDir, Path.GetFileName(entry)));
                }
            }
            foreach (var entry in itensPacote)
            {
                var alvo = Path.Combine(appDir, Path.GetFileName(entry));
                instalados.Add(alvo);
                CopiarItem(entry, alvo, copiadorCustom);
            }
        }
        catch
        {
            DesfazerSubstituicao(appDir, backupDir, instalados);
            throw;
        }
        TentarExcluir(backupDir);
    }

    public static string GerarScriptSubstituicaoPs1(
        PlanoAplicacaoAtualizacao plano,
        int pidAtual,
        IEnumerable<string?>? caminhosDadosUsuario = null)
    {
        Directory.CreateDirectory(plano.DiretorioStaging);
        var extrasPlano = plano.CaminhosProtegidosExtras ?? [];
        var todosCaminhos = caminhosDadosUsuario is null
            ? extrasPlano
            : extrasPlano.Concat(caminhosDadosUsuario);

        var protegidos = ResolverItensProtegidos(plano.DiretorioApp, todosCaminhos);
        var caminhoLista = Path.Combine(plano.DiretorioStaging, NomeArquivoItensProtegidos);
        File.WriteAllLines(
            caminhoLista,
            protegidos.OrderBy(x => x, StringComparer.OrdinalIgnoreCase),
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

        var caminhoPs1 = Path.Combine(plano.DiretorioStaging, "aplicar_atualizacao.ps1");
        File.WriteAllText(
            caminhoPs1,
            ScriptSubstituicaoEstaticoPs1,
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        return caminhoPs1;
    }

    public static ProcessStartInfo CriarStartInfoScriptSubstituicao(
        string caminhoPs1,
        PlanoAplicacaoAtualizacao plano,
        int pidAtual,
        bool noRelaunch = false)
    {
        var appDir = Path.GetFullPath(plano.DiretorioApp);
        var stagingDir = Path.GetFullPath(plano.DiretorioStaging);
        var srcDir = Path.GetFullPath(plano.DiretorioExtraido);
        var exePath = Path.Combine(appDir, "ACE.exe");
        var protectedListPath = Path.Combine(stagingDir, NomeArquivoItensProtegidos);

        var psi = new ProcessStartInfo
        {
            FileName = "powershell.exe",
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        psi.ArgumentList.Add("-NoProfile");
        psi.ArgumentList.Add("-NonInteractive");
        psi.ArgumentList.Add("-ExecutionPolicy");
        psi.ArgumentList.Add("Bypass");
        psi.ArgumentList.Add("-WindowStyle");
        psi.ArgumentList.Add("Hidden");
        psi.ArgumentList.Add("-File");
        psi.ArgumentList.Add(Path.GetFullPath(caminhoPs1));
        psi.ArgumentList.Add("-AppDir");
        psi.ArgumentList.Add(appDir);
        psi.ArgumentList.Add("-StagingDir");
        psi.ArgumentList.Add(stagingDir);
        psi.ArgumentList.Add("-WaitPid");
        psi.ArgumentList.Add(pidAtual.ToString(CultureInfo.InvariantCulture));
        psi.ArgumentList.Add("-ExePath");
        psi.ArgumentList.Add(exePath);
        psi.ArgumentList.Add("-ProtectedListFile");
        psi.ArgumentList.Add(protectedListPath);
        psi.ArgumentList.Add("-SourceDir");
        psi.ArgumentList.Add(srcDir);
        if (noRelaunch)
        {
            psi.ArgumentList.Add("-NoRelaunch");
        }
        return psi;
    }

    public static bool ExecutarPlanoAtualizacao(
        PlanoAplicacaoAtualizacao plano,
        int pidAtual,
        ConfiguracaoSistema? cfg = null)
    {
        var extras = ExtrairCaminhosDadosConfiguracao(cfg);
        var ps1 = GerarScriptSubstituicaoPs1(plano, pidAtual, extras);
        return DispararScriptSubstituicao(ps1, plano, pidAtual);
    }

    public static bool DispararScriptSubstituicao(
        string caminhoPs1,
        PlanoAplicacaoAtualizacao plano,
        int pidAtual)
    {
        var psi = CriarStartInfoScriptSubstituicao(caminhoPs1, plano, pidAtual);
        Process.Start(psi);
        return true;
    }

    /// <summary>Só saem da pasta do ACE os itens que o pacote repõe e os binários antigos do próprio app.</summary>
    private static bool EhItemSubstituivel(
        string caminho,
        IReadOnlySet<string> nomesPacote,
        IReadOnlySet<string> protegidos)
    {
        var nome = Path.GetFileName(caminho);
        if (EhItemProtegido(nome, protegidos))
        {
            return false;
        }
        return nomesPacote.Contains(nome)
            || (File.Exists(caminho)
                && SufixosBinariosApp.Any(s => nome.EndsWith(s, StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>Um backup residual pode guardar a única cópia de um item: recupera antes de descartar.</summary>
    private static void RecuperarBackupResidual(string appDir, string backupDir)
    {
        if (!Directory.Exists(backupDir))
        {
            return;
        }
        foreach (var entry in Directory.GetFileSystemEntries(backupDir))
        {
            var alvo = Path.Combine(appDir, Path.GetFileName(entry));
            if (!Path.Exists(alvo))
            {
                MoverItem(entry, alvo);
            }
        }
        Directory.Delete(backupDir, recursive: true);
    }

    /// <summary>Remove somente o que esta execução instalou e devolve somente o que ela moveu.</summary>
    private static void DesfazerSubstituicao(string appDir, string backupDir, IEnumerable<string> instalados)
    {
        foreach (var alvo in instalados)
        {
            TentarExcluir(alvo);
        }

        var restaurouTudo = true;
        foreach (var entry in Directory.GetFileSystemEntries(backupDir))
        {
            try
            {
                MoverItem(entry, Path.Combine(appDir, Path.GetFileName(entry)));
            }
            catch
            {
                // Mantém o item no backup para a próxima execução recuperar.
                restaurouTudo = false;
            }
        }
        if (restaurouTudo)
        {
            TentarExcluir(backupDir);
        }
    }

    private static void MoverItem(string origem, string destino)
    {
        if (Directory.Exists(origem))
        {
            Directory.Move(origem, destino);
        }
        else
        {
            File.Move(origem, destino);
        }
    }

    private static void CopiarItem(string origem, string destino, Func<string, string, bool>? copiadorCustom)
    {
        if (Directory.Exists(origem))
        {
            Directory.CreateDirectory(destino);
            foreach (var entry in Directory.GetFileSystemEntries(origem))
            {
                CopiarItem(entry, Path.Combine(destino, Path.GetFileName(entry)), copiadorCustom);
            }
        }
        else if (copiadorCustom is null)
        {
            File.Copy(origem, destino, overwrite: true);
        }
        else if (!copiadorCustom(origem, destino))
        {
            throw new IOException($"Falha simulada ao copiar arquivo de atualização: {Path.GetFileName(origem)}");
        }
    }

    private static void TentarExcluir(string caminho)
    {
        try
        {
            if (Directory.Exists(caminho))
            {
                Directory.Delete(caminho, recursive: true);
            }
            else
            {
                File.Delete(caminho);
            }
        }
        catch
        {
            // Melhor esforço: um resíduo não invalida a troca nem a restauração dos demais itens.
        }
    }
}
