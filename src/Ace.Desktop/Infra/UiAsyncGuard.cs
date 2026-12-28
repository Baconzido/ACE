using Avalonia;
using Avalonia.Threading;

namespace Ace.Desktop.Infra;

/// <summary>Guarda centralizada para execução segura de ações assíncronas disparadas por eventos de UI.</summary>
public static class UiAsyncGuard
{
    public static Action<Exception>? LoggerGlobal { get; set; }

    public static async void FireAndForget(
        Func<Task> acao,
        Action<string>? aoFalharUi = null,
        Action<Exception>? logger = null)
        => await ExecutarAsync(acao, aoFalharUi, logger).ConfigureAwait(false);

    public static async Task ExecutarAsync(
        Func<Task> acao,
        Action<string>? aoFalharUi = null,
        Action<Exception>? logger = null)
    {
        try
        {
            await acao().ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            // Cancelamento intencional não é tratado como erro.
        }
        catch (Exception ex)
        {
            (logger ?? LoggerGlobal)?.Invoke(ex);
            if (aoFalharUi is null) { return; }

            var msg = string.IsNullOrWhiteSpace(ex.Message) ? ex.GetType().Name : ex.Message;
            if (Application.Current is not null && !Dispatcher.UIThread.CheckAccess())
            {
                Dispatcher.UIThread.Post(() => aoFalharUi(msg));
            }
            else
            {
                aoFalharUi(msg);
            }
        }
    }
}
