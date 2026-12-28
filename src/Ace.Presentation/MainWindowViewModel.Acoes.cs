using Ace.Domain;

namespace Ace.Presentation;

/// <summary>Ações assíncronas e comandos de usuário do MainWindowViewModel.</summary>
public sealed partial class MainWindowViewModel
{
    public Task SincronizarTemporadaAsync(CancellationToken ct = default)
        => SelecionarTemporadaAsync(Grade.EstacaoSelecionada, Grade.AnoSelecionado, forcarRede: false, ct);

    public Task SincronizarTemporadaAsync(bool forcarRede, CancellationToken ct = default)
        => SelecionarTemporadaAsync(Grade.EstacaoSelecionada, Grade.AnoSelecionado, forcarRede, ct);

    public Task SelecionarTemporadaAsync(string season, int year, CancellationToken ct = default)
        => SelecionarTemporadaAsync(season, year, forcarRede: false, ct);

    public async Task SelecionarTemporadaAsync(string season, int year, bool forcarRede, CancellationToken ct = default)
    {
        var seq = Interlocked.Increment(ref _syncSeq);
        using var escopo = IniciarOperacaoOcupada();
        _gui.Dispatch(() =>
        {
            Grade.EstacaoSelecionada = season;
            Grade.AnoSelecionado = year;
            Rodape.MensagemStatus = $"Sincronizando temporada {Grade.EstacaoSelecionada} {Grade.AnoSelecionado}...";
        });
        try
        {
            var est = ProfileOptions.NormalizarEstacao(season);
            var anoSeg = Math.Max(ProfileOptions.AnoMinimoTemporada, year);
            var itens = await _controller.SincronizarTemporadaAsync(est, anoSeg, forcarRede, ct).ConfigureAwait(false);
            if (seq != Volatile.Read(ref _syncSeq)) { return; }
            AnimeSeasonCardDto[] visiveis = [];
            _gui.Dispatch(() =>
            {
                Grade.DefinirDadosBrutos(itens, selecionarDiaInicial: true);
                visiveis = Grade.Filtrada.ToArray();
                RecarregarSnapshot();
                Rodape.MensagemStatus = "Temporada atualizada.";
            });
            if (_controller.ObterConfiguracaoAtual().AutoTranslateSynopses && visiveis.Length > 0) { DispararTraducaoSinopsesEmSegundoPlano(visiveis, ct); }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { _gui.Dispatch(() => Rodape.MensagemStatus = $"Falha ao sincronizar temporada: {ex.Message}"); }
    }

    public async Task ExpandirOuTraduzirSinopseAsync(int anilistId, CancellationToken ct = default)
    {
        Grade.AlternarExpansaoSinopse(anilistId);
        var card = Grade.ObterCardPorId(anilistId);
        if (card is null || !card.SynopsisExpanded || !string.IsNullOrWhiteSpace(card.TranslatedSynopsis) || string.IsNullOrWhiteSpace(card.SynopsisShort)) { return; }
        var pt = await _controller.TraduzirSinopseAsync(anilistId, card.SynopsisShort, ct).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(pt)) { _gui.Dispatch(() => Grade.AplicarTraducaoSinopse(anilistId, pt)); }
    }

    public async Task<string?> BaixarCapaAsync(int anilistId, string? coverUrl, CancellationToken ct = default)
    {
        var caminho = await _controller.BaixarCapaAsync(anilistId, coverUrl, ct).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(caminho)) { _gui.Dispatch(() => Grade.AtualizarCapaLocal(anilistId, caminho)); }
        return caminho;
    }

    public Task<IReadOnlyList<AnimeSeasonCardDto>> BuscarAnimesGlobalAsync(string query, int page = 1, CancellationToken ct = default)
        => _controller.BuscarAnimesGlobalAsync(query, page, ct);

    public async Task ExecutarCicloAsync(CancellationToken ct = default)
    {
        using var escopo = IniciarOperacaoOcupada("Executando ciclo do pipeline...");
        try
        {
            await _controller.ExecutarCicloAgoraAsync(ct).ConfigureAwait(false);
            _gui.Dispatch(RecarregarSnapshot);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { _gui.Dispatch(() => Rodape.MensagemStatus = $"Falha no ciclo: {ex.Message}"); }
    }

    public async Task OtimizarHardlinksAsync(CancellationToken ct = default)
    {
        using var escopo = IniciarOperacaoOcupada();
        try
        {
            var res = await _controller.OtimizarHardlinksAsync(ct).ConfigureAwait(false);
            var msg = string.IsNullOrWhiteSpace(res.Mensagem) ? $"Hardlinks otimizados: {res.HardlinksCriados} criado(s)." : res.Mensagem;
            _gui.Dispatch(() => Rodape.MensagemStatus = msg);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { _gui.Dispatch(() => Rodape.MensagemStatus = $"Falha ao otimizar hardlinks: {ex.Message}"); }
    }

    public async Task LimparAssistidosObraAsync(int anilistId, CancellationToken ct = default)
    {
        var res = await _controller.LimparAssistidosObraAsync(anilistId, ct).ConfigureAwait(false);
        _gui.Dispatch(() => { Rodape.MensagemStatus = res.Mensagem; RecarregarSnapshot(); });
    }

    public async Task LimparTodosAssistidosAsync(CancellationToken ct = default)
    {
        var res = await _controller.LimparTodosAssistidosAsync(ct).ConfigureAwait(false);
        _gui.Dispatch(() => { Rodape.MensagemStatus = res.Mensagem; RecarregarSnapshot(); });
    }

    public Task AdicionarAnimeAsync(int anilistId, CancellationToken ct = default) => AdicionarAnimeComPerfilAsync(anilistId, new SearchProfile(), ct);
    public async Task AdicionarAnimeComPerfilAsync(int anilistId, SearchProfile perfil, CancellationToken ct = default)
    {
        await _controller.AdicionarAWatchlistAsync(anilistId, perfil, ct).ConfigureAwait(false);
        _gui.Dispatch(() => { Grade.MarcarTracked(anilistId, true); RecarregarSnapshot(); });
    }

    public void DispensarOnboarding() { var c = _controller.ObterConfiguracaoAtual(); if (!c.OnboardingDispensado) { _controller.SalvarConfiguracao(c with { OnboardingDispensado = true }); } _controller.AlternarScheduler(true); RecarregarSnapshot(); }
    public async Task RemoverAnimeAsync(int anilistId, CancellationToken ct = default)
    {
        await _controller.RemoverDaWatchlistAsync(anilistId, ct).ConfigureAwait(false);
        _gui.Dispatch(() => { Grade.MarcarTracked(anilistId, false); RecarregarSnapshot(); });
    }

    public void SalvarPerfilAnime(int anilistId, SearchProfile perfil) { if (_controller.AtualizarPerfilBusca(anilistId, perfil)) { Rodape.MensagemStatus = "Perfil de busca atualizado."; RecarregarSnapshot(); } }
    public void AlternarRecolhimentoAnime(int anilistId) { var ids = _controller.ObterAnimesRecolhidos().ToHashSet(); if (!ids.Add(anilistId)) { ids.Remove(anilistId); } _controller.SalvarAnimesRecolhidos(ids); RecarregarSnapshot(); }
    public void DefinirRecolhimentoTodos(IEnumerable<int> idsAnimes, bool recolher) { _controller.SalvarAnimesRecolhidos(recolher ? idsAnimes.Distinct() : []); RecarregarSnapshot(); }
    public Task BuscarEpisodioAsync(string episodeId, CancellationToken ct = default) => _controller.BuscarEpisodioManualAsync(episodeId, ct);
    public Task ReproduzirEpisodioAsync(string episodeId, CancellationToken ct = default) => _controller.ReproduzirEpisodioAsync(episodeId, ct);
    public Task ReproduzirEpisodioAsync(string episodeId, bool fromBeginning, CancellationToken ct = default) => _controller.ReproduzirEpisodioAsync(episodeId, fromBeginning, ct);
    public async Task<(bool Concluido, bool Excluido, string Mensagem)> ConcluirEpisodioAsync(string episodeId, bool excluirVideo, bool sempreExcluir = false, CancellationToken ct = default)
    {
        var res = await _controller.ConcluirEpisodioAsync(episodeId, excluirVideo, sempreExcluir, ct).ConfigureAwait(false);
        _gui.Dispatch(() => { Rodape.MensagemStatus = res.Mensagem; RecarregarSnapshot(); });
        return res;
    }

    public bool AbrirPastaEpisodio(string episodeId) => _controller.AbrirPastaEpisodio(episodeId);
    public Task AlternarAssistidoAsync(string episodeId, bool watched, CancellationToken ct = default) => _controller.AlternarAssistidoAsync(episodeId, watched, ct);
    public Task ResetarErroEpisodioAsync(string episodeId, CancellationToken ct = default) => _controller.ResetarErroEpisodioAsync(episodeId, ct);
    public async Task ReconciliarBatchObraAsync(int anilistId, string? pastaExtra = null, CancellationToken ct = default)
    {
        var r = await _controller.ReconciliarBatchObraAsync(anilistId, pastaExtra, ct).ConfigureAwait(false);
        _gui.Dispatch(() => { Rodape.MensagemStatus = r.Mensagem; RecarregarSnapshot(); });
    }

    public Task ForcarTraducaoEpisodioAsync(string episodeId, CancellationToken ct = default) => _controller.ForcarTraducaoEpisodioAsync(episodeId, ct);
    public Task<(ReleaseCandidate? Candidato, string? Erro)> BuscarCandidatoSubstituicaoPtAsync(string episodeId, CancellationToken ct = default) => _controller.BuscarCandidatoSubstituicaoPtAsync(episodeId, ct);
    public async Task<(bool Iniciado, string Mensagem)> ConfirmarSubstituicaoPtAsync(string episodeId, ReleaseCandidate candidato, CancellationToken ct = default)
    {
        var r = await _controller.ConfirmarSubstituicaoPtAsync(episodeId, candidato, ct).ConfigureAwait(false);
        _gui.Dispatch(() => { Rodape.MensagemStatus = r.Mensagem; RecarregarSnapshot(); });
        return r;
    }

    public async Task AlternarSubstituicaoPtAsync(EpisodeViewDto ep, CancellationToken ct = default)
    {
        string msg;
        if (ep.EmSubstituicao) { await _controller.CancelarSubstituicaoPtAsync(ep.EpisodeId, ct).ConfigureAwait(false); msg = "Substituição PT-BR cancelada."; }
        else { (_, msg) = await _controller.BuscarEIniciarSubstituicaoPtAsync(ep.EpisodeId, ct).ConfigureAwait(false); }
        _gui.Dispatch(() => { Rodape.MensagemStatus = msg; RecarregarSnapshot(); });
    }

    public void IgnorarVersaoAtualizacao(string versao) { var c = _controller.ObterConfiguracaoAtual(); _controller.SalvarConfiguracao(c with { VersaoAtualizacaoIgnorada = versao }); RecarregarSnapshot(); }
    private async Task VerificarAtualizacaoSilenciosaAsync(CancellationToken ct) { try { var res = await _controller.VerificarAtualizacaoAceAsync(ct).ConfigureAwait(false); if (res.Disponivel) { _gui.Dispatch(() => AtualizacaoDisponivel = res); } } catch { } }
    public bool AbrirPastaBiblioteca(int? anilistId = null) => _controller.AbrirPastaBiblioteca(anilistId);
    public void AlterarTema(string tema) { var r = ThemeTokens.ResolverChaveTema(tema); _controller.SalvarTema(r); TemaAtual = r; PaletaAtual = ThemeTokens.ObterPaleta(r); }
    public void AlternarScheduler() { _controller.AlternarScheduler(!StatusSistema.SchedulerAtivo); StatusSistema = _controller.ObterStatusSistema(); }
    public string ObterNivelLog() => _controller.ObterNivelLog();
    public void DefinirNivelLog(string nivel) => _controller.DefinirNivelLog(nivel);

    public async Task TraduzirSinopsesVisiveisEmSegundoPlanoAsync(CancellationToken ct = default)
    {
        var tcs = new TaskCompletionSource<AnimeSeasonCardDto[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        _gui.Dispatch(() => tcs.TrySetResult(Grade.Filtrada.ToArray()));
        var snapshot = await tcs.Task.WaitAsync(ct).ConfigureAwait(false);
        var token = RenovarTokenSinopses(ct);
        await TraduzirSinopsesBatchAsync(snapshot, token).ConfigureAwait(false);
    }

    private void DispararTraducaoSinopsesEmSegundoPlano(AnimeSeasonCardDto[] snapshot, CancellationToken ct)
    {
        var token = RenovarTokenSinopses(ct);
        _ = TraduzirSinopsesBatchAsync(snapshot, token);
    }

    private CancellationToken RenovarTokenSinopses(CancellationToken ct)
    {
        lock (_sinopseCtsLock)
        {
            _sinopsesCts?.Cancel();
            _sinopsesCts?.Dispose();
            _sinopsesCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            return _sinopsesCts.Token;
        }
    }

    private async Task TraduzirSinopsesBatchAsync(AnimeSeasonCardDto[] snapshot, CancellationToken ct)
    {
        try
        {
            foreach (var card in snapshot)
            {
                if (_disposed || ct.IsCancellationRequested || !string.IsNullOrWhiteSpace(card.TranslatedSynopsis) || string.IsNullOrWhiteSpace(card.SynopsisShort)) { continue; }
                try
                {
                    var pt = await _controller.TraduzirSinopseAsync(card.AnilistId, card.SynopsisShort, ct).ConfigureAwait(false);
                    if (!_disposed && !ct.IsCancellationRequested && !string.IsNullOrWhiteSpace(pt)) { _gui.Dispatch(() => Grade.AplicarTraducaoSinopse(card.AnilistId, pt)); }
                }
                catch (OperationCanceledException) { return; }
                catch (Exception ex) { _gui.Dispatch(() => Rodape.RegistrarLinha($"[AVISO] Falha ao traduzir sinopse #{card.AnilistId}: {ex.Message}")); }
            }
        }
        catch (OperationCanceledException) { }
    }
}
