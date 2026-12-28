using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Ace.Adapters.System;

/// <summary>Logger persistente diário em disco com sanitização de credenciais, retenção de 7 dias e teto de 20 MB.</summary>
public sealed class AceFileLogger : IDisposable
{
    public const long TetoArquivoBytes = 20L * 1024 * 1024;
    public const int DiasRetencaoPadrao = 7;

    private static readonly Regex ReCredenciaisUrl = new(
        @"://[^/\s:@]+:[^@\s]+@",
        RegexOptions.Compiled);

    private static readonly Regex ReSegredoChaveValor = new(
        """(password|senha|api[_-]?key|token)((?:_\w+)?["']?\s*[:=]\s*)(?:"(?:\\.|[^"\\])*"|'[^']*'|\S+)""",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex ReCabecalhoAutorizacao = new(
        """\b(authorization["']?\s*[:=]\s*["']?(?:(?:bearer|basic)\s+)?|bearer\s+)[\w.~+/=-]+""",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly UTF8Encoding Utf8SemBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly Lock _sync = new();
    private string _pastaLogs;
    private string _nivel;
    private StreamWriter? _writer;
    private string _caminhoAtual = string.Empty;
    private string _dataAtual = string.Empty;
    private long _bytesEscritos;
    private bool _hooksInstalados;
    private bool _disposed;

    public AceFileLogger(string? pastaLogs = null, string nivelInicial = "INFO")
    {
        _pastaLogs = ResolverPastaLogsGravavel(pastaLogs);
        _nivel = NormalizarNivel(nivelInicial);
        ExpurgarLogsAntigos();
    }

    public string PastaLogs => _pastaLogs;

    public string NivelAtual
    {
        get { lock (_sync) { return _nivel; } }
    }

    public void DefinirNivel(string? nivel)
    {
        lock (_sync)
        {
            _nivel = NormalizarNivel(nivel);
        }
    }

    public void DefinirPastaLogs(string? novaPasta)
    {
        lock (_sync)
        {
            FecharWriterNoLock();
            _pastaLogs = ResolverPastaLogsGravavel(novaPasta);
            _dataAtual = string.Empty;
        }
    }

    public void RegistrarLinha(string linha)
    {
        if (_disposed || string.IsNullOrWhiteSpace(linha))
        {
            return;
        }

        string nivel;
        lock (_sync)
        {
            if (_disposed) { return; }
            nivel = _nivel;
        }

        if (nivel == "INFO" && EhLinhaDebug(linha))
        {
            return;
        }

        var sanitizada = SanitizarSegredos(linha);
        var texto = sanitizada.EndsWith('\n') ? sanitizada : $"{sanitizada}{Environment.NewLine}";
        var bytesTexto = Utf8SemBom.GetByteCount(texto);
        var dataStamp = DateTime.Now.ToString("yyyyMMdd", CultureInfo.InvariantCulture);

        var virouDia = false;
        lock (_sync)
        {
            if (_disposed) { return; }
            try
            {
                var caminho = Path.Combine(_pastaLogs, $"ace_{dataStamp}.log");
                if (_dataAtual != dataStamp)
                {
                    if (!string.IsNullOrEmpty(_dataAtual))
                    {
                        virouDia = true;
                    }
                    FecharWriterNoLock();
                    _dataAtual = dataStamp;
                }
                else if (_caminhoAtual != caminho || _writer is null)
                {
                    FecharWriterNoLock();
                }

                if (_writer is not null && _bytesEscritos + bytesTexto > TetoArquivoBytes)
                {
                    FecharWriterNoLock();
                    File.Move(caminho, $"{caminho}.bak", overwrite: true);
                }

                if (_writer is null)
                {
                    Directory.CreateDirectory(_pastaLogs);
                    if (File.Exists(caminho) && new FileInfo(caminho).Length + bytesTexto > TetoArquivoBytes)
                    {
                        File.Move(caminho, $"{caminho}.bak", overwrite: true);
                    }
                    var fs = new FileStream(caminho, FileMode.Append, FileAccess.Write, FileShare.Read);
                    _bytesEscritos = fs.Length;
                    _caminhoAtual = caminho;
                    _writer = new StreamWriter(fs, Utf8SemBom) { AutoFlush = true };
                }

                _writer.Write(texto);
                _bytesEscritos += bytesTexto;
            }
            catch
            {
                FecharWriterNoLock();
            }
        }

        if (virouDia)
        {
            ExpurgarLogsAntigos();
        }
    }

    public static string SanitizarSegredos(string texto)
    {
        var semUrlCred = ReCredenciaisUrl.Replace(texto, "://***:***@");
        var semCabecalho = ReCabecalhoAutorizacao.Replace(semUrlCred, "$1***");
        return ReSegredoChaveValor.Replace(semCabecalho, "$1$2***");
    }

    public int ExpurgarLogsAntigos(int diasRetencao = DiasRetencaoPadrao, DateTime? referenciaLocal = null)
    {
        var limite = (referenciaLocal ?? DateTime.Now).AddDays(-Math.Max(1, diasRetencao));
        var removidos = 0;
        string pasta;
        lock (_sync) { pasta = _pastaLogs; }

        if (!Directory.Exists(pasta)) { return 0; }
        foreach (var arq in Directory.EnumerateFiles(pasta, "*.log*"))
        {
            try
            {
                var nome = Path.GetFileName(arq);
                if (!nome.StartsWith("ace_", StringComparison.OrdinalIgnoreCase)
                    && !nome.StartsWith("omnime_", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                if (File.GetLastWriteTime(arq) < limite)
                {
                    File.Delete(arq);
                    removidos++;
                }
            }
            catch
            {
                // Ignora arquivo bloqueado ou sem permissão durante expurgo.
            }
        }
        return removidos;
    }

    public void InstalarHooksExcecao()
    {
        lock (_sync)
        {
            if (_hooksInstalados) { return; }
            _hooksInstalados = true;
        }
        AppDomain.CurrentDomain.UnhandledException += AoCapturarUnhandledException;
        TaskScheduler.UnobservedTaskException += AoCapturarUnobservedTaskException;
    }

    private void FecharWriterNoLock()
    {
        try
        {
            _writer?.Dispose();
        }
        catch
        {
            // Ignora falha ao fechar stream durante rotação/dispose.
        }
        _writer = null;
        _caminhoAtual = string.Empty;
        _bytesEscritos = 0;
    }

    private void AoCapturarUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        var desc = e.ExceptionObject is Exception ex ? $"{ex.GetType().Name}: {ex.Message}" : "Erro fatal desconhecido";
        RegistrarLinha($"{DateTime.Now:HH:mm:ss} [ERRO] Exceção não tratada (terminating={e.IsTerminating}): {desc}");
    }

    private void AoCapturarUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        var ex = e.Exception.Flatten();
        RegistrarLinha($"{DateTime.Now:HH:mm:ss} [ERRO] Tarefa em segundo plano falhou: {ex.InnerException?.Message ?? ex.Message}");
    }

    private static string NormalizarNivel(string? nivel) =>
        string.Equals((nivel ?? string.Empty).Trim(), "DEBUG", StringComparison.OrdinalIgnoreCase)
            ? "DEBUG"
            : "INFO";

    private static bool EhLinhaDebug(string linha) =>
        linha.Contains("[DEBUG]", StringComparison.OrdinalIgnoreCase)
        || linha.Contains("[DEV]", StringComparison.OrdinalIgnoreCase);

    private static string ResolverPastaLogsGravavel(string? desejada)
    {
        string[] candidatos =
        [
            desejada ?? string.Empty,
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ACE", "logs"),
            Path.Combine(Path.GetTempPath(), "ace_logs"),
        ];

        foreach (var cand in candidatos)
        {
            var limpo = cand.Trim();
            if (string.IsNullOrEmpty(limpo)) { continue; }
            try
            {
                var abs = Path.GetFullPath(limpo);
                Directory.CreateDirectory(abs);
                var sent = Path.Combine(abs, $".w_{Guid.NewGuid():N}.tmp");
                File.WriteAllText(sent, "ok");
                File.Delete(sent);
                return abs;
            }
            catch
            {
                // Fallback automático para diretório com permissão de escrita.
            }
        }
        return Path.Combine(Path.GetTempPath(), "ace_logs");
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) { return; }
            _disposed = true;
            FecharWriterNoLock();
            if (_hooksInstalados)
            {
                AppDomain.CurrentDomain.UnhandledException -= AoCapturarUnhandledException;
                TaskScheduler.UnobservedTaskException -= AoCapturarUnobservedTaskException;
                _hooksInstalados = false;
            }
        }
    }
}
