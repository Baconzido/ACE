using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Ace.Architecture.Tests;

public sealed class ReleaseAndPackagingTests
{
    private static string ObterRaizRepositorio()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "ACE.sln")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }
        throw new InvalidOperationException("Raiz do repositório (ACE.sln) não encontrada.");
    }

    [Fact]
    public void DirectoryBuildProps_DefineNet10VersaoEWarningsAsErrors()
    {
        var propsPath = Path.Combine(ObterRaizRepositorio(), "Directory.Build.props");
        var doc = XDocument.Load(propsPath);
        var pg = doc.Root?.Element("PropertyGroup");

        Assert.NotNull(pg);
        Assert.Equal("net10.0", pg!.Element("TargetFramework")?.Value.Trim());
        Assert.Equal("true", pg.Element("TreatWarningsAsErrors")?.Value.Trim());
        Assert.False(string.IsNullOrWhiteSpace(pg.Element("Version")?.Value));
    }

    [Fact]
    public void AceDesktopCsproj_DefineWinExeEProibeSingleFile()
    {
        var csprojPath = Path.Combine(ObterRaizRepositorio(), "src", "Ace.Desktop", "Ace.Desktop.csproj");
        var doc = XDocument.Load(csprojPath);
        var pg = doc.Root?.Elements("PropertyGroup").FirstOrDefault(e => e.Element("AssemblyName") is not null);

        Assert.NotNull(pg);
        Assert.Equal("ACE", pg!.Element("AssemblyName")?.Value.Trim());
        Assert.Equal("WinExe", pg.Element("OutputType")?.Value.Trim());
        Assert.Equal("false", pg.Element("PublishSingleFile")?.Value.Trim());
    }

    [Fact]
    public void InnoSetupScript_PreservaAppIdEPrivilegesLowest()
    {
        var issPath = Path.Combine(ObterRaizRepositorio(), "packaging", "ace_setup.iss");
        var conteudo = File.ReadAllText(issPath);

        Assert.Contains("AppId={{7D2C6E5B-9E3A-4B61-A53E-6E8B93F2184C}}", conteudo, StringComparison.Ordinal);
        Assert.Contains("PrivilegesRequired=lowest", conteudo, StringComparison.Ordinal);
        Assert.Contains("ACE-v{#AppVersion}-Setup", conteudo, StringComparison.Ordinal);
    }

    [Fact]
    public void PipelinePublicacaoDotnet_GaranteSha256ELicenses()
    {
        var raiz = ObterRaizRepositorio();
        var scriptPath = Path.Combine(raiz, "packaging", "publish_dotnet.ps1");
        var workflowPath = Path.Combine(raiz, ".github", "workflows", "release-dotnet.yml");
        var noticesPath = Path.Combine(raiz, "LICENSES", "THIRD_PARTY_NOTICES.txt");

        Assert.True(File.Exists(scriptPath));
        Assert.True(File.Exists(workflowPath));
        Assert.True(File.Exists(noticesPath));

        var script = File.ReadAllText(scriptPath);
        Assert.Contains("SHA256SUMS.txt", script, StringComparison.Ordinal);
        Assert.Contains("LICENSES", script, StringComparison.Ordinal);
        Assert.Contains("-p:PublishSingleFile=false", script, StringComparison.Ordinal);

        var workflow = File.ReadAllText(workflowPath);
        Assert.Contains("publish_dotnet.ps1", workflow, StringComparison.Ordinal);
        Assert.Contains("SHA256SUMS.txt", workflow, StringComparison.Ordinal);
    }

    [Fact]
    public void RepositorioNaoContemCodigoPythonLegado()
    {
        var raiz = ObterRaizRepositorio();

        string[] arquivosProibidos =
        [
            "ACE.py",
            "prototipo_interface_ace.py",
            "requirements.txt",
            "pyproject.toml",
            "pytest.ini",
            Path.Combine("packaging", "build.py"),
            Path.Combine("packaging", "inno_installer.py"),
            Path.Combine("LICENSES", "PySide6-LGPLv3.txt"),
            Path.Combine(".github", "workflows", "release.yml"),
            Path.Combine("tests", "conftest.py"),
        ];

        foreach (var rel in arquivosProibidos)
        {
            Assert.False(File.Exists(Path.Combine(raiz, rel)), $"Arquivo legado encontrado: {rel}");
        }

        string[] diretoriosProibidos =
        [
            "ace",
            Path.Combine("tests", "unit"),
            Path.Combine("tests", "e2e"),
            Path.Combine("tests", "fakes"),
        ];

        foreach (var rel in diretoriosProibidos)
        {
            Assert.False(Directory.Exists(Path.Combine(raiz, rel)), $"Diretório legado encontrado: {rel}");
        }

        var arquivosPy = new List<string>();
        arquivosPy.AddRange(Directory.EnumerateFiles(raiz, "*.py", SearchOption.TopDirectoryOnly));

        foreach (var pasta in new[] { "src", "tests", "packaging" })
        {
            var dirPasta = Path.Combine(raiz, pasta);
            if (!Directory.Exists(dirPasta))
            {
                continue;
            }
            foreach (var arq in Directory.EnumerateFiles(dirPasta, "*.py", SearchOption.AllDirectories))
            {
                if (arq.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
                    || arq.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                arquivosPy.Add(Path.GetRelativePath(raiz, arq));
            }
        }

        Assert.Empty(arquivosPy);
    }

    [Fact]
    public void IntegracoesView_UsaUrlOficialDoTradutorDeLegendas()
    {
        var raiz = ObterRaizRepositorio();
        var viewPath = Path.Combine(raiz, "src", "Ace.Desktop", "Modals", "ConfigTabs", "AbaConfigIntegracoesView.axaml");
        var conteudo = File.ReadAllText(viewPath);

        Assert.Contains($"{Ace.Domain.InfoVersao.UrlTradutorRepo}/releases", conteudo, StringComparison.Ordinal);
        Assert.DoesNotContain("CaioRosa96/TradutorLegendas26", conteudo, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void InfoVersao_DeveCorresponderExatamenteAVersaoDoDirectoryBuildProps()
    {
        var raiz = ObterRaizRepositorio();
        var propsDoc = XDocument.Load(Path.Combine(raiz, "Directory.Build.props"));
        var pg = propsDoc.Root?.Element("PropertyGroup");
        Assert.NotNull(pg);

        var versaoProps = pg!.Element("Version")?.Value.Trim();
        var infoVersionProps = pg.Element("InformationalVersion")?.Value.Trim();
        Assert.Equal(Ace.Domain.InfoVersao.Numero, versaoProps);
        Assert.Equal(Ace.Domain.InfoVersao.Numero, infoVersionProps);

        var issConteudo = File.ReadAllText(Path.Combine(raiz, "packaging", "ace_setup.iss"));
        Assert.Contains("AppMutex=Local\\ACE_MediaPVR_SingleInstance_Mutex", issConteudo, StringComparison.Ordinal);

        var programConteudo = File.ReadAllText(Path.Combine(raiz, "src", "Ace.Desktop", "Program.cs"));
        Assert.Contains(@"Local\ACE_MediaPVR_SingleInstance_Mutex", programConteudo, StringComparison.Ordinal);
    }

    [Fact]
    public void DocumentacaoVersionada_NaoDeveConterLinksRelativosQuebradosNemFileUris()
    {
        var raiz = ObterRaizRepositorio();
        var docs = new List<string>
        {
            Path.Combine(raiz, "README.md"),
            Path.Combine(raiz, "AGENTS.md"),
            Path.Combine(raiz, "CHANGELOG.md"),
        };

        var pastaDocs = Path.Combine(raiz, "docs");
        if (Directory.Exists(pastaDocs))
        {
            docs.AddRange(Directory.EnumerateFiles(pastaDocs, "*.md", SearchOption.AllDirectories)
                .Where(p => !p.Contains($"{Path.DirectorySeparatorChar}rascunhos{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)));
        }

        var reLink = new Regex(@"\[[^\]]+\]\(([^)]+)\)", RegexOptions.CultureInvariant);
        var problemas = new List<string>();

        foreach (var arq in docs.Where(File.Exists))
        {
            var relDoc = Path.GetRelativePath(raiz, arq);
            var conteudo = File.ReadAllText(arq);
            if (conteudo.Contains("file:///", StringComparison.OrdinalIgnoreCase))
            {
                problemas.Add($"{relDoc}: contém link file:///");
            }

            var dirDoc = Path.GetDirectoryName(arq)!;
            foreach (Match m in reLink.Matches(conteudo))
            {
                var href = m.Groups[1].Value.Trim();
                if (href.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                    || href.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                    || href.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase)
                    || href.StartsWith('#'))
                {
                    continue;
                }

                var caminhoRel = href.Split('#')[0];
                if (string.IsNullOrWhiteSpace(caminhoRel))
                {
                    continue;
                }

                var destino = Path.GetFullPath(Path.Combine(dirDoc, caminhoRel));
                if (!File.Exists(destino) && !Directory.Exists(destino))
                {
                    problemas.Add($"{relDoc}: link relativo quebrado -> '{href}'");
                }
            }
        }

        Assert.Empty(problemas);
    }
}
