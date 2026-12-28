using Ace.Domain;
using Ace.Ports;

namespace Ace.Presentation;

/// <summary>Operações simuladas de armazenamento, ferramentas, atualizações e sistema do MockAppController.</summary>
public sealed partial class MockAppController
{
    public async Task<ResultadoOtimizacaoBiblioteca> OtimizarHardlinksAsync(CancellationToken ct = default)
    {
        await YieldSeConfiguradoAsync(ct).ConfigureAwait(false);
        return new(0, 0, 0, 0, 0, [], "Biblioteca verificada (0 arquivo(s)).");
    }

    public async Task<DiagnosticoArmazenamentoDisco> InspecionarArmazenamentoAsync(CancellationToken ct = default)
    {
        await YieldSeConfiguradoAsync(ct).ConfigureAwait(false);
        lock (_sync) { return _helper.InspecionarArmazenamento(_config, _watchlist); }
    }

    public Task<ResultadoLimpezaSobrasDisco> LimparSobrasDiscoAsync(bool removerTorrentsOrfaos = true, CancellationToken ct = default)
        => LimparSobrasDiscoAsync(true, false, removerTorrentsOrfaos, ct);

    public async Task<ResultadoLimpezaSobrasDisco> LimparSobrasDiscoAsync(
        bool incluirSobrasTemp,
        bool incluirOrfaosBiblioteca,
        bool removerTorrentsOrfaos = true,
        CancellationToken ct = default)
    {
        await YieldSeConfiguradoAsync(ct).ConfigureAwait(false);
        ResultadoLimpezaSobrasDisco res;
        lock (_sync) { res = _helper.LimparSobrasDisco(); }
        RegistrarLog($"[MOCK] Sobras limpas: {res.ArquivosRemovidos} arquivo(s).");
        EstadoAtualizado?.Invoke();
        return res;
    }

    public bool PossuiArquivosParaMigrar(string pastaOrigem) => false;

    public async Task<ResultadoMigracaoBiblioteca> MigrarTempDownloadsLegadoAsync(CancellationToken ct = default)
    {
        await YieldSeConfiguradoAsync(ct).ConfigureAwait(false);
        lock (_sync) { return new(true, true, _config.LibraryDir, _config.LibraryDir, 0, 0, 1, _config.TempDownloadsDir, "Nenhuma pasta legada encontrada (mock)."); }
    }

    public ResultadoMigracaoBiblioteca AvaliarMigracaoBiblioteca(string novaPasta)
    {
        lock (_sync) { return _helper.AvaliarMigracao(_config, novaPasta); }
    }

    public async Task<ResultadoMigracaoBiblioteca> MigrarBibliotecaAsync(string novaPasta, CancellationToken ct = default)
    {
        await YieldSeConfiguradoAsync(ct).ConfigureAwait(false);
        ResultadoMigracaoBiblioteca res;
        lock (_sync) { var par = _helper.ExecutarMigracao(_config, novaPasta); res = par.Resultado; _config = par.NovaConfig; }
        RegistrarLog($"[MOCK] {res.Message}");
        EstadoAtualizado?.Invoke();
        return res;
    }

    public async Task<(int Removidos, long BytesLiberados, string Mensagem)> LimparAssistidosObraAsync(int anilistId, CancellationToken ct = default)
    {
        await YieldSeConfiguradoAsync(ct).ConfigureAwait(false);
        (int Removidos, long BytesLiberados, string Mensagem) r;
        List<string> msgs = [];
        lock (_sync) { r = _catHelper.LimparAssistidosObra(_watchlist, anilistId, m => msgs.Add(m)); }
        EmitirLogs(msgs);
        if (r.Removidos > 0) { EstadoAtualizado?.Invoke(); }
        return r;
    }

    public async Task<(int Removidos, long BytesLiberados, string Mensagem)> LimparTodosAssistidosAsync(CancellationToken ct = default)
    {
        int[] ids;
        lock (_sync) { ids = _watchlist.Select(w => w.AnilistId).ToArray(); }
        var totArqs = 0; long totBytes = 0;
        foreach (var id in ids) { var r = await LimparAssistidosObraAsync(id, ct).ConfigureAwait(false); totArqs += r.Removidos; totBytes += r.BytesLiberados; }
        return (totArqs, totBytes, $"Limpeza global mock: {totArqs} vídeo(s) removido(s) ({Formatadores.FormatarTamanhoBytes(totBytes)}).");
    }

    public bool AbrirPastaBiblioteca(int? anilistId = null) => true;
    public DiagnosticoFerramentasDto DetectarFerramentas() { lock (_sync) { return _helper.DetectarFerramentas(); } }

    public async Task<ResultadoVerificacaoAtualizacao> VerificarAtualizacaoAceAsync(CancellationToken ct = default)
    {
        await YieldSeConfiguradoAsync(ct).ConfigureAwait(false);
        return SimularAtualizacaoDisponivel
            ? new("ace", InfoVersao.Numero, "9.9.9", Disponivel: true, PodeAutoAtualizar: true, ModoExecucao: "mock")
            : new("ace", InfoVersao.Numero, ModoExecucao: "mock");
    }

    public async Task<ResultadoVerificacaoAtualizacao> VerificarAtualizacaoTradutorAsync(CancellationToken ct = default)
    {
        await YieldSeConfiguradoAsync(ct).ConfigureAwait(false);
        return await _helper.VerificarAtualizacaoTradutorAsync().ConfigureAwait(false);
    }

    public async Task<PlanoAplicacaoAtualizacao> PrepararAtualizacaoAceAsync(ResultadoVerificacaoAtualizacao resultado, Action<double, string>? aoProgredir = null, CancellationToken ct = default)
    {
        await YieldSeConfiguradoAsync(ct).ConfigureAwait(false);
        aoProgredir?.Invoke(0.5, "Baixando pacote mock...");
        aoProgredir?.Invoke(1.0, "Pacote mock validado.");
        return await _helper.PrepararAtualizacaoAceAsync(resultado).ConfigureAwait(false);
    }

    public bool AplicarAtualizacaoAce(PlanoAplicacaoAtualizacao plano) => true;
    public async Task<string> BaixarTradutorPortatilAsync(Action<double, string>? aoProgredir = null, CancellationToken ct = default) => await ExecutarDownloadFerramentaMockAsync(@"C:\Mock\bin\TradutorLegendas\tdl-cli.exe", aoProgredir, ct).ConfigureAwait(false);
    public async Task<string> BaixarMpchcPortatilAsync(Action<double, string>? aoProgredir = null, CancellationToken ct = default) => await ExecutarDownloadFerramentaMockAsync(@"C:\Mock\bin\mpc-hc\mpc-hc64.exe", aoProgredir, ct).ConfigureAwait(false);
    public async Task<bool> InstalarViaWingetAsync(string ferramenta, CancellationToken ct = default) { await YieldSeConfiguradoAsync(ct).ConfigureAwait(false); return true; }
    public async Task<string> AtualizarTradutorAsync(Action<double, string>? aoProgredir = null, CancellationToken ct = default) => await ExecutarDownloadFerramentaMockAsync(@"C:\Mock\bin\TradutorLegendas\tdl-cli.exe", aoProgredir, ct).ConfigureAwait(false);
    public Task<(bool Sucesso, string Mensagem)> PrepararTudoAutomaticamenteAsync(Action<double, string>? aoProgredir = null, CancellationToken ct = default) { aoProgredir?.Invoke(1.0, "Ferramentas mock 4/4 prontas."); return Task.FromResult((true, "Todas as 4 ferramentas mock estão prontas.")); }

    public SystemStatusDto ObterStatusSistema()
    {
        lock (_sync)
        {
            var pendentes = _watchlist.SelectMany(w => w.Episodes).Count(e => e.Status is EpisodeUiStatus.Buscando or EpisodeUiStatus.Erro or EpisodeUiStatus.Aguardando);
            var baixando = _watchlist.SelectMany(w => w.Episodes).Count(e => e.Status is EpisodeUiStatus.Baixando or EpisodeUiStatus.Traduzindo);
            return new(true, true, true, true, _schedulerAtivo, pendentes, baixando, DevMode: _config.DevMode, ModoQb: _config.QbModo == ModoQBittorrent.Gerenciado ? "zero_config" : "manual", QbProcessoGerenciado: false);
        }
    }

    public string ObterTemaAtual() { lock (_sync) { return _config.Tema; } }
    public void SalvarTema(string tema) { lock (_sync) { _config = _config with { Tema = ThemeTokens.ResolverChaveTema(tema) }; } EstadoAtualizado?.Invoke(); }
    public ConfiguracaoSistema ObterConfiguracaoAtual() { lock (_sync) { return _config; } }
    public void SalvarConfiguracao(ConfiguracaoSistema novaConfig) { lock (_sync) { _config = novaConfig; } EstadoAtualizado?.Invoke(); }
    public async Task<DiagnosticoConexaoDownloader> TestarConexaoQbAsync(CancellationToken ct = default) { await YieldSeConfiguradoAsync(ct).ConfigureAwait(false); ConfiguracaoSistema cfg; lock (_sync) { cfg = _config; } return await _helper.TestarConexaoQbAsync(cfg).ConfigureAwait(false); }
    public async Task<DiagnosticoConexaoDownloader> TestarConexaoQbAsync(ConfiguracaoSistema configTransitoria, CancellationToken ct = default) { await YieldSeConfiguradoAsync(ct).ConfigureAwait(false); return await _helper.TestarConexaoQbAsync(configTransitoria).ConfigureAwait(false); }
    public async Task<(bool Iniciado, string Mensagem)> IniciarQbGerenciadoAsync(CancellationToken ct = default) { await YieldSeConfiguradoAsync(ct).ConfigureAwait(false); ConfiguracaoSistema cfg; lock (_sync) { cfg = _config; } return await _helper.IniciarQbGerenciadoAsync(cfg).ConfigureAwait(false); }
    public string ObterNivelLog() { lock (_sync) { return _nivelLog; } }
    public void DefinirNivelLog(string nivel) { lock (_sync) { _nivelLog = string.Equals(nivel, "DEBUG", StringComparison.OrdinalIgnoreCase) ? "DEBUG" : "INFO"; } }
    public bool AbrirUrl(string url) => !string.IsNullOrWhiteSpace(url);
    public bool AbrirPastaLogs() => true;
    public bool AbrirPastaBanco() => true;
    public bool AbrirPastaCache() => true;
    public DiagnosticoAmbienteDto ColetarDiagnosticoAmbiente() { lock (_sync) { return _helper.ColetarDiagnosticoMock(_config, ObterStatusSistema(), _watchlist); } }
    public ResultadoLimpezaCacheDevDto LimparCachesTemporadaESinopses() { ResultadoLimpezaCacheDevDto res; lock (_sync) { res = _helper.LimparCacheDevMock(); } RegistrarLog($"[DEV] {res.Mensagem}"); return res; }
    public void AlternarScheduler(bool ativo) { lock (_sync) { _schedulerAtivo = ativo; } EstadoAtualizado?.Invoke(); }
    public IReadOnlyList<string> ObterLogsRecentes() { lock (_sync) { return _logs.ToArray(); } }

    private async Task<string> ExecutarDownloadFerramentaMockAsync(string caminho, Action<double, string>? aoProgredir, CancellationToken ct)
    {
        await YieldSeConfiguradoAsync(ct).ConfigureAwait(false);
        aoProgredir?.Invoke(0.5, "Em andamento...");
        aoProgredir?.Invoke(1.0, "Concluído.");
        return caminho;
    }

    private async Task<(bool Iniciado, string Mensagem)> ExecutarSubstituicaoPtAsync(string episodeId, CancellationToken ct)
    {
        await YieldSeConfiguradoAsync(ct).ConfigureAwait(false);
        (bool Iniciado, string Mensagem) r;
        List<string> msgs = [];
        lock (_sync) { r = _catHelper.IniciarSubstituicaoPtMock(_watchlist, episodeId, m => msgs.Add(m)); }
        EmitirLogs(msgs);
        EstadoAtualizado?.Invoke();
        return r;
    }

    private async Task EditarEpAsync(string episodeId, Func<EpisodeViewDto, EpisodeViewDto> transformar, CancellationToken ct)
    {
        await YieldSeConfiguradoAsync(ct).ConfigureAwait(false);
        bool alt;
        lock (_sync) { alt = _catHelper.AtualizarEpisodio(_watchlist, episodeId, transformar); }
        if (alt) { EstadoAtualizado?.Invoke(); }
    }
}
