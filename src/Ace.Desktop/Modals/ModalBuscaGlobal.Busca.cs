using Ace.Desktop.Infra;
using Ace.Presentation;
using Avalonia.Threading;

namespace Ace.Desktop.Modals;

/// <summary>Execução cancelável e sequenciada da busca global e tradução de sinopses no modal.</summary>
public sealed partial class ModalBuscaGlobal
{
    private void AgendarBuscaComDebounce()
    {
        if (_fechando) { return; }
        _debounceCts?.Cancel();
        _debounceCts?.Dispose();
        _debounceCts = CancellationTokenSource.CreateLinkedTokenSource(_modalCts.Token);
        var token = _debounceCts.Token;
        var atrasoMs = EasterEggSearchDetector.EhGatilhoDoom(TxtBusca.Text)
            ? EasterEggSearchDetector.AtrasoConfirmacaoDebounceMs
            : 350;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(atrasoMs, token).ConfigureAwait(false);
                if (!token.IsCancellationRequested && !_fechando)
                {
                    await Dispatcher.UIThread.InvokeAsync(ExecutarBuscaAsync);
                }
            }
            catch (OperationCanceledException)
            {
                // Novo caractere digitado ou fechamento do modal.
            }
        }, token);
    }

    private async Task ExecutarBuscaAsync()
    {
        if (_fechando) { return; }
        var termo = (TxtBusca.Text ?? string.Empty).Trim();
        if (EasterEggSearchDetector.EhGatilhoDoom(termo))
        {
            _debounceCts?.Cancel();
            await DoomEasterEggNavigator.TentarAbrirSeGatilhoAsync(termo, _vm, this, TxtBusca, RestaurarTextoBuscaAnterior).ConfigureAwait(true);
            return;
        }
        if (termo.Length < 2)
        {
            Interlocked.Increment(ref _buscaSeq);
            _ultimoTermoValido = string.Empty;
            _resultados.Clear();
            ListaResultados.ItemsSource = Array.Empty<AnimeSeasonCardDto>();
            TxtStatus.Text = "Digite ao menos 2 caracteres para buscar no AniList.";
            AtualizarBotoesPagina();
            return;
        }

        var seq = Interlocked.Increment(ref _buscaSeq);
        _ultimoTermoValido = termo;
        TxtStatus.Text = $"Buscando \"{termo}\" (página {_paginaAtual})...";
        try
        {
            var itens = await _vm.BuscarAnimesGlobalAsync(termo, _paginaAtual, _modalCts.Token).ConfigureAwait(true);
            if (_fechando || seq != Volatile.Read(ref _buscaSeq)) { return; }
            _resultados.Clear();
            _resultados.AddRange(itens);
            ListaResultados.ItemsSource = _resultados.ToArray();
            TxtStatus.Text = _resultados.Count == 0
                ? "Nenhum anime encontrado para este termo."
                : $"{_resultados.Count} resultado(s) encontrado(s).";
            _ = TraduzirPrimeirasSinopsesAsync(seq, _modalCts.Token);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!_fechando && seq == Volatile.Read(ref _buscaSeq)) { TxtStatus.Text = $"Falha ao consultar AniList: {ex.Message}"; }
        }
        if (!_fechando) { AtualizarBotoesPagina(); }
    }

    private async Task TraduzirPrimeirasSinopsesAsync(long seq, CancellationToken ct)
    {
        if (_fechando || ct.IsCancellationRequested || !_vm.Controller.ObterConfiguracaoAtual().AutoTranslateSynopses) { return; }
        foreach (var card in _resultados.Take(10).ToArray())
        {
            if (_fechando || ct.IsCancellationRequested || seq != Volatile.Read(ref _buscaSeq)) { return; }
            if (!string.IsNullOrWhiteSpace(card.TranslatedSynopsis) || string.IsNullOrWhiteSpace(card.SynopsisShort)) { continue; }
            try
            {
                var pt = await _vm.Controller.TraduzirSinopseAsync(card.AnilistId, card.SynopsisShort, ct).ConfigureAwait(true);
                if (_fechando || ct.IsCancellationRequested || seq != Volatile.Read(ref _buscaSeq)) { return; }
                var idx = _resultados.FindIndex(r => r.AnilistId == card.AnilistId);
                if (idx >= 0 && !string.IsNullOrWhiteSpace(pt))
                {
                    _resultados[idx] = _resultados[idx] with { TranslatedSynopsis = pt };
                    ListaResultados.ItemsSource = _resultados.ToArray();
                }
            }
            catch (OperationCanceledException) { return; }
            catch { /* Mantém sinopse original em falha isolada. */ }
        }
    }

    private void AtualizarBotoesPagina()
    {
        TxtPagina.Text = $"Página {_paginaAtual}";
        BtnPaginaAnterior.IsEnabled = _paginaAtual > 1;
        BtnProximaPagina.IsEnabled = _resultados.Count >= 10;
    }

    private void RestaurarTextoBuscaAnterior()
    {
        _restaurandoTexto = true;
        try { TxtBusca.Text = _ultimoTermoValido; }
        finally { _restaurandoTexto = false; }
    }
}
