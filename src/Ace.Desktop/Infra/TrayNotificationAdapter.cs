using Ace.Ports;
using Avalonia.Controls;
using Avalonia.Threading;

namespace Ace.Desktop.Infra;

/// <summary>Adaptador discreto de notificações do sistema via bandeja do Avalonia.</summary>
public sealed class TrayNotificationAdapter : INotificationPort, IDisposable
{
    private readonly Lock _sync = new();
    private TrayIcon? _trayIcon;
    private Action<string>? _log;
    private string _ultimoChave = string.Empty;
    private bool _disposed;

    public void VincularTrayIcon(TrayIcon? trayIcon)
    {
        lock (_sync)
        {
            if (!_disposed) { _trayIcon = trayIcon; }
        }
    }

    public void ConfigurarLog(Action<string>? log)
    {
        lock (_sync)
        {
            if (!_disposed) { _log = log; }
        }
    }

    public void Notificar(string titulo, string mensagem)
    {
        var t = (titulo ?? string.Empty).Trim();
        var m = (mensagem ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(t) && string.IsNullOrEmpty(m)) { return; }

        var chave = $"{t}|{m}";
        TrayIcon? tray;
        Action<string>? log;
        lock (_sync)
        {
            if (_disposed || string.Equals(_ultimoChave, chave, StringComparison.Ordinal)) { return; }
            _ultimoChave = chave;
            tray = _trayIcon;
            log = _log;
        }

        var textoCompleto = string.IsNullOrEmpty(m) ? t : $"{t}: {m}";
        log?.Invoke($"[INFO] {textoCompleto}");

        if (tray is not null)
        {
            Dispatcher.UIThread.Post(() =>
            {
                lock (_sync)
                {
                    if (_disposed) { return; }
                }
                try { tray.ToolTipText = $"ACE — {textoCompleto}"; }
                catch (ObjectDisposedException) { }
            });
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            _disposed = true;
            _trayIcon = null;
            _log = null;
        }
    }
}
