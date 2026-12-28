namespace Ace.Desktop.Controllers;

/// <summary>Monitoramento resiliente em segundo plano da sessão ativa do player.</summary>
public sealed partial class EpisodiosController
{
    private void IniciarLoopMonitoramentoPlayer()
    {
        CancellationTokenSource cts;
        lock (_monitorLock)
        {
            _monitorCts?.Cancel();
            _monitorCts?.Dispose();
            cts = new CancellationTokenSource();
            _monitorCts = cts;
        }

        _playerMgr.MonitorDedicadoAtivo = true;
        _ = Task.Run(async () =>
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
            try
            {
                while (await timer.WaitForNextTickAsync(cts.Token).ConfigureAwait(false))
                {
                    if (string.IsNullOrEmpty(_playerMgr.ActivePlayerEpisodeId)) { break; }
                    try
                    {
                        await _playerMgr.MonitorarSessaoPlayerAtivaAsync(cts.Token).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        _log($"[AVISO] Falha transitória no monitoramento do player: {ex.Message}");
                    }
                }
            }
            catch (OperationCanceledException) { }
            finally
            {
                lock (_monitorLock)
                {
                    if (ReferenceEquals(_monitorCts, cts)) { _playerMgr.MonitorDedicadoAtivo = false; }
                }
            }
        }, cts.Token);
    }

    public void Dispose()
    {
        lock (_monitorLock)
        {
            _playerMgr.MonitorDedicadoAtivo = false;
            _monitorCts?.Cancel();
            _monitorCts?.Dispose();
            _monitorCts = null;
        }
    }
}
