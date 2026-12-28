using Ace.Adapters.System;
using Ace.Ports;

namespace Ace.Adapters.Tests;

/// <summary>Regressões do auto-atualizador: nada que não seja do pacote pode sumir, com sucesso ou com falha.</summary>
public sealed class OnedirUpdateRollbackTests : IDisposable
{
    private readonly string _tempDir = Directory.CreateTempSubdirectory("ace_onedir_rb_").FullName;
    private readonly string _appDir;
    private readonly string _staging;
    private readonly string _srcDir;

    public OnedirUpdateRollbackTests()
    {
        _appDir = Directory.CreateDirectory(Path.Combine(_tempDir, "app")).FullName;
        _staging = Directory.CreateDirectory(Path.Combine(_tempDir, "staging")).FullName;
        _srcDir = Directory.CreateDirectory(Path.Combine(_staging, "extraido")).FullName;

        foreach (var nome in new[] { "ACE.exe", "a.dll", "b.dll", "c.dll", "d.dll" })
        {
            Gravar(_appDir, nome, "v1");
            Gravar(_srcDir, nome, "v2");
        }
        Gravar(_appDir, "Obsoleta.dll", "v1");
        Gravar(_appDir, Path.Combine("LICENSES", "aviso.txt"), "v1");
        Gravar(_srcDir, Path.Combine("LICENSES", "aviso.txt"), "v2");
        Gravar(_srcDir, "Nova.dll", "v2");

        Gravar(_appDir, Path.Combine("MinhasLegendas", "ep01.srt"), "usuario");
        Gravar(_appDir, "anotacoes.txt", "usuario");
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    [Fact]
    public void AplicarSubstituicaoDireta_ComSucesso_TrocaBinariosEPreservaItensDesconhecidos()
    {
        OnedirUpdateHelper.AplicarSubstituicaoDiretaComRollback(_appDir, _srcDir);
        ConferirAtualizado();
    }

    [Fact]
    public void AplicarSubstituicaoDireta_ComFalhaNaCopia_RestauraVersaoAnteriorEPreservaItensDesconhecidos()
    {
        Assert.Throws<IOException>(() => OnedirUpdateHelper.AplicarSubstituicaoDiretaComRollback(
            _appDir,
            _srcDir,
            (origem, destino) =>
            {
                if (Path.GetFileName(origem) == "c.dll") { return false; }
                File.Copy(origem, destino, overwrite: true);
                return true;
            }));
        ConferirVersaoAnterior();
    }

    [Fact]
    public void AplicarSubstituicaoDireta_ComArquivoEmUsoAoMoverParaBackup_NaoApagaItensAindaNaoCopiados()
    {
        // Somente o Windows recusa mover arquivo aberto sem compartilhamento.
        if (!OperatingSystem.IsWindows()) { return; }

        using (AbrirSemCompartilhar("b.dll"))
        {
            Assert.ThrowsAny<IOException>(() =>
                OnedirUpdateHelper.AplicarSubstituicaoDiretaComRollback(_appDir, _srcDir));
        }
        ConferirVersaoAnterior();
    }

    [Fact]
    public void AplicarSubstituicaoDireta_ComBackupResidual_RecuperaArquivoQueSoExisteNoBackup()
    {
        Gravar(_appDir, Path.Combine(OnedirUpdateHelper.PastaBackup, "so_no_backup.txt"), "usuario");
        Gravar(_appDir, Path.Combine(OnedirUpdateHelper.PastaBackup, "a.dll"), "v0");

        OnedirUpdateHelper.AplicarSubstituicaoDiretaComRollback(_appDir, _srcDir);

        ConferirAtualizado();
        Assert.Equal("usuario", Ler("so_no_backup.txt"));
    }

    [Fact]
    public async Task ScriptSubstituicao_ComSucesso_TrocaBinariosEPreservaItensDesconhecidos()
    {
        if (!OperatingSystem.IsWindows()) { return; }

        Assert.Equal(0, await ExecutarScriptAsync());
        ConferirAtualizado();
    }

    [Fact]
    public async Task ScriptSubstituicao_ComArquivoEmUsoAoMoverParaBackup_RestauraTudo()
    {
        if (!OperatingSystem.IsWindows()) { return; }

        using (AbrirSemCompartilhar("b.dll"))
        {
            Assert.Equal(1, await ExecutarScriptAsync());
        }
        ConferirVersaoAnterior();
    }

    [Fact]
    public async Task ScriptSubstituicao_ComFalhaNaCopia_RestauraTudo()
    {
        if (!OperatingSystem.IsWindows()) { return; }

        using (new FileStream(Path.Combine(_srcDir, "c.dll"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.Equal(1, await ExecutarScriptAsync());
        }
        ConferirVersaoAnterior();
    }

    [Fact]
    public async Task ScriptSubstituicao_ComPacoteSemExecutavel_NaoAlteraInstalacao()
    {
        if (!OperatingSystem.IsWindows()) { return; }

        File.Delete(Path.Combine(_srcDir, "ACE.exe"));
        Assert.Equal(1, await ExecutarScriptAsync());
        ConferirVersaoAnterior();
    }

    private async Task<int> ExecutarScriptAsync()
    {
        var plano = new PlanoAplicacaoAtualizacao(
            "2.1.0", _appDir, _staging, _srcDir, Path.Combine(_staging, "ace.zip"), "abc");
        var ps1 = OnedirUpdateHelper.GerarScriptSubstituicaoPs1(plano, 0);
        var psi = OnedirUpdateHelper.CriarStartInfoScriptSubstituicao(ps1, plano, 0, noRelaunch: true);
        using var proc = global::System.Diagnostics.Process.Start(psi)!;
        await proc.WaitForExitAsync();
        return proc.ExitCode;
    }

    private void ConferirAtualizado()
    {
        foreach (var nome in new[] { "ACE.exe", "a.dll", "b.dll", "c.dll", "d.dll", "Nova.dll", Path.Combine("LICENSES", "aviso.txt") })
        {
            Assert.Equal("v2", Ler(nome));
        }
        Assert.False(File.Exists(Path.Combine(_appDir, "Obsoleta.dll")));
        ConferirItensUsuarioESemResiduos();
    }

    private void ConferirVersaoAnterior()
    {
        foreach (var nome in new[] { "ACE.exe", "a.dll", "b.dll", "c.dll", "d.dll", "Obsoleta.dll", Path.Combine("LICENSES", "aviso.txt") })
        {
            Assert.Equal("v1", Ler(nome));
        }
        Assert.False(File.Exists(Path.Combine(_appDir, "Nova.dll")));
        ConferirItensUsuarioESemResiduos();
    }

    private void ConferirItensUsuarioESemResiduos()
    {
        Assert.Equal("usuario", Ler(Path.Combine("MinhasLegendas", "ep01.srt")));
        Assert.Equal("usuario", Ler("anotacoes.txt"));
        Assert.False(Directory.Exists(Path.Combine(_appDir, OnedirUpdateHelper.PastaBackup)));
    }

    private FileStream AbrirSemCompartilhar(string nome)
        => new(Path.Combine(_appDir, nome), FileMode.Open, FileAccess.Read, FileShare.None);

    private string Ler(string relativo)
    {
        var caminho = Path.Combine(_appDir, relativo);
        return File.Exists(caminho) ? File.ReadAllText(caminho) : $"<ausente: {relativo}>";
    }

    private static void Gravar(string raiz, string relativo, string conteudo)
    {
        var caminho = Path.Combine(raiz, relativo);
        Directory.CreateDirectory(Path.GetDirectoryName(caminho)!);
        File.WriteAllText(caminho, conteudo);
    }
}
