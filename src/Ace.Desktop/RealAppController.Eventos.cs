using Ace.Desktop.Infra;
using Ace.Domain;
using Ace.Ports;
using Ace.Presentation;
using Ace.Services;

namespace Ace.Desktop;

/// <summary>Delegação dos métodos de fachada IAppControllerPort, eventos, logs e recarga de integrações.</summary>
public sealed partial class RealAppController
{
    public Task<IReadOnlyList<AnimeSeasonCardDto>> CarregarTemporadaCacheAsync(CancellationToken ct = default) => _catalogoCtrl.CarregarTemporadaCacheAsync(ct);
    public Task<IReadOnlyList<AnimeSeasonCardDto>> SincronizarTemporadaAsync(CancellationToken ct = default) => _catalogoCtrl.SincronizarTemporadaAsync(ct);
    public Task<IReadOnlyList<AnimeSeasonCardDto>> SincronizarTemporadaAsync(string? season, int? year, CancellationToken ct = default) => _catalogoCtrl.SincronizarTemporadaAsync(season, year, ct);
    public Task<IReadOnlyList<AnimeSeasonCardDto>> SincronizarTemporadaAsync(string? season, int? year, bool forcarRede, CancellationToken ct = default) => _catalogoCtrl.SincronizarTemporadaAsync(season, year, forcarRede, ct);
    public Task<IReadOnlyList<AnimeSeasonCardDto>> BuscarAnimesGlobalAsync(string query, int page = 1, CancellationToken ct = default) => _catalogoCtrl.BuscarAnimesGlobalAsync(query, page, ct);
    public Task<string?> TraduzirSinopseAsync(int anilistId, string sinopseOriginal, CancellationToken ct = default) => _catalogoCtrl.TraduzirSinopseAsync(anilistId, sinopseOriginal, ct);
    public Task<string?> BaixarCapaAsync(int anilistId, string? coverUrl, CancellationToken ct = default) => _catalogoCtrl.BaixarCapaAsync(anilistId, coverUrl, ct);
    public IReadOnlyList<TrackedAnimeDto> ListarWatchlistSnapshot() => _catalogoCtrl.ListarWatchlistSnapshot();
    public Task AdicionarAWatchlistAsync(int anilistId, CancellationToken ct = default) => _catalogoCtrl.AdicionarAWatchlistAsync(anilistId, ct);
    public Task AdicionarAWatchlistAsync(int anilistId, SearchProfile perfilInicial, CancellationToken ct = default) => _catalogoCtrl.AdicionarAWatchlistAsync(anilistId, perfilInicial, ct);
    public Task RemoverDaWatchlistAsync(int anilistId, CancellationToken ct = default) => _catalogoCtrl.RemoverDaWatchlistAsync(anilistId, ct);
    public bool AtualizarPerfilBusca(int anilistId, SearchProfile novoPerfil) => _catalogoCtrl.AtualizarPerfilBusca(anilistId, novoPerfil);
    public IReadOnlySet<int> ObterAnimesRecolhidos() => _catalogoCtrl.ObterAnimesRecolhidos();
    public void SalvarAnimesRecolhidos(IEnumerable<int> ids) => _catalogoCtrl.SalvarAnimesRecolhidos(ids);
    public Task<ResultadoReconciliacaoBatch> ReconciliarBatchObraAsync(int anilistId, string? pastaExtra = null, CancellationToken ct = default) => _catalogoCtrl.ReconciliarBatchObraAsync(anilistId, pastaExtra, ct);

    public Task ExecutarCicloAgoraAsync(CancellationToken ct = default) => _episodiosCtrl.ExecutarCicloAgoraAsync(ct);
    public Task BuscarEpisodioManualAsync(string episodeId, CancellationToken ct = default) => _episodiosCtrl.BuscarEpisodioManualAsync(episodeId, ct);
    public Task ReproduzirEpisodioAsync(string episodeId, CancellationToken ct = default) => _episodiosCtrl.ReproduzirEpisodioAsync(episodeId, ct);
    public Task ReproduzirEpisodioAsync(string episodeId, bool fromBeginning, CancellationToken ct = default) => _episodiosCtrl.ReproduzirEpisodioAsync(episodeId, fromBeginning, ct);
    public Task AlternarAssistidoAsync(string episodeId, bool watched, CancellationToken ct = default) => _episodiosCtrl.AlternarAssistidoAsync(episodeId, watched, ct);
    public Task<(bool Concluido, bool Excluido, string Mensagem)> ConcluirEpisodioAsync(string episodeId, bool excluirVideo, bool sempreExcluir = false, CancellationToken ct = default) => _episodiosCtrl.ConcluirEpisodioAsync(episodeId, excluirVideo, sempreExcluir, ct);
    public bool AbrirPastaEpisodio(string episodeId) => _episodiosCtrl.AbrirPastaEpisodio(episodeId);
    public Task ResetarErroEpisodioAsync(string episodeId, CancellationToken ct = default) => _episodiosCtrl.ResetarErroEpisodioAsync(episodeId, ct);
    public Task<IReadOnlyList<ReleaseCandidateItemDto>> ListarCandidatosEpisodioAsync(string episodeId, CancellationToken ct = default) => _episodiosCtrl.ListarCandidatosEpisodioAsync(episodeId, ct);
    public Task EnfileirarReleaseManualAsync(string episodeId, ReleaseCandidate candidato, CancellationToken ct = default) => _episodiosCtrl.EnfileirarReleaseManualAsync(episodeId, candidato, ct);
    public Task ForcarTraducaoEpisodioAsync(string episodeId, CancellationToken ct = default) => _episodiosCtrl.ForcarTraducaoEpisodioAsync(episodeId, ct);
    public Task<(ReleaseCandidate? Candidato, string? Erro)> BuscarCandidatoSubstituicaoPtAsync(string episodeId, CancellationToken ct = default) => _episodiosCtrl.BuscarCandidatoSubstituicaoPtAsync(episodeId, ct);
    public Task<(bool Iniciado, string Mensagem)> ConfirmarSubstituicaoPtAsync(string episodeId, ReleaseCandidate candidato, CancellationToken ct = default) => _episodiosCtrl.ConfirmarSubstituicaoPtAsync(episodeId, candidato, ct);
    public Task<(bool Iniciado, string Mensagem)> BuscarEIniciarSubstituicaoPtAsync(string episodeId, CancellationToken ct = default) => _episodiosCtrl.BuscarEIniciarSubstituicaoPtAsync(episodeId, ct);
    public Task CancelarSubstituicaoPtAsync(string episodeId, CancellationToken ct = default) => _episodiosCtrl.CancelarSubstituicaoPtAsync(episodeId, ct);

    public Task<ResultadoOtimizacaoBiblioteca> OtimizarHardlinksAsync(CancellationToken ct = default) => _armazenamentoCtrl.OtimizarHardlinksAsync(ct);
    public Task<DiagnosticoArmazenamentoDisco> InspecionarArmazenamentoAsync(CancellationToken ct = default) => _armazenamentoCtrl.InspecionarArmazenamentoAsync(ct);
    public Task<ResultadoLimpezaSobrasDisco> LimparSobrasDiscoAsync(bool removerTorrentsOrfaos = true, CancellationToken ct = default) => _armazenamentoCtrl.LimparSobrasDiscoAsync(removerTorrentsOrfaos, ct);
    public Task<ResultadoLimpezaSobrasDisco> LimparSobrasDiscoAsync(bool incluirSobrasTemp, bool incluirOrfaosBiblioteca, bool removerTorrentsOrfaos = true, CancellationToken ct = default) => _armazenamentoCtrl.LimparSobrasDiscoAsync(incluirSobrasTemp, incluirOrfaosBiblioteca, removerTorrentsOrfaos, ct);
    public bool PossuiArquivosParaMigrar(string pastaOrigem) => _armazenamentoCtrl.PossuiArquivosParaMigrar(pastaOrigem);
    public Task<ResultadoMigracaoBiblioteca> MigrarTempDownloadsLegadoAsync(CancellationToken ct = default) => _armazenamentoCtrl.MigrarTempDownloadsLegadoAsync(ct);
    public ResultadoMigracaoBiblioteca AvaliarMigracaoBiblioteca(string novaPasta) => _armazenamentoCtrl.AvaliarMigracaoBiblioteca(novaPasta);
    public Task<ResultadoMigracaoBiblioteca> MigrarBibliotecaAsync(string novaPasta, CancellationToken ct = default) => _armazenamentoCtrl.MigrarBibliotecaAsync(novaPasta, ct);
    public Task<(int Removidos, long BytesLiberados, string Mensagem)> LimparAssistidosObraAsync(int anilistId, CancellationToken ct = default) => _armazenamentoCtrl.LimparAssistidosObraAsync(anilistId, ct);
    public Task<(int Removidos, long BytesLiberados, string Mensagem)> LimparTodosAssistidosAsync(CancellationToken ct = default) => _armazenamentoCtrl.LimparTodosAssistidosAsync(ct);
    public bool AbrirPastaBiblioteca(int? anilistId = null) => _armazenamentoCtrl.AbrirPastaBiblioteca(anilistId);

    public DiagnosticoFerramentasDto DetectarFerramentas() => _atualizacaoCtrl.DetectarFerramentas();
    public Task<ResultadoVerificacaoAtualizacao> VerificarAtualizacaoAceAsync(CancellationToken ct = default) => _atualizacaoCtrl.VerificarAtualizacaoAceAsync(ct);
    public Task<ResultadoVerificacaoAtualizacao> VerificarAtualizacaoTradutorAsync(CancellationToken ct = default) => _atualizacaoCtrl.VerificarAtualizacaoTradutorAsync(ct);
    public Task<PlanoAplicacaoAtualizacao> PrepararAtualizacaoAceAsync(ResultadoVerificacaoAtualizacao resultado, Action<double, string>? aoProgredir = null, CancellationToken ct = default) => _atualizacaoCtrl.PrepararAtualizacaoAceAsync(resultado, aoProgredir, ct);
    public bool AplicarAtualizacaoAce(PlanoAplicacaoAtualizacao plano) => _atualizacaoCtrl.AplicarAtualizacaoAce(plano);
    public Task<string> BaixarTradutorPortatilAsync(Action<double, string>? aoProgredir = null, CancellationToken ct = default) => _atualizacaoCtrl.BaixarTradutorPortatilAsync(aoProgredir, ct);
    public Task<string> BaixarMpchcPortatilAsync(Action<double, string>? aoProgredir = null, CancellationToken ct = default) => _atualizacaoCtrl.BaixarMpchcPortatilAsync(aoProgredir, ct);
    public Task<bool> InstalarViaWingetAsync(string ferramenta, CancellationToken ct = default) => _atualizacaoCtrl.InstalarViaWingetAsync(ferramenta, ct);
    public Task<string> AtualizarTradutorAsync(Action<double, string>? aoProgredir = null, CancellationToken ct = default) => _atualizacaoCtrl.AtualizarTradutorAsync(aoProgredir, ct);
    public Task<(bool Sucesso, string Mensagem)> PrepararTudoAutomaticamenteAsync(Action<double, string>? aoProgredir = null, CancellationToken ct = default) => _atualizacaoCtrl.PrepararTudoAutomaticamenteAsync(aoProgredir, ct);

    public SystemStatusDto ObterStatusSistema() => _configCtrl.ObterStatusSistema();
    public string ObterTemaAtual() => _configCtrl.ObterTemaAtual();
    public void SalvarTema(string tema) => _configCtrl.SalvarTema(tema);
    public void AlternarScheduler(bool ativo) => _configCtrl.AlternarScheduler(ativo);
    public ConfiguracaoSistema ObterConfiguracaoAtual() => _configCtrl.ObterConfiguracaoAtual();
    public void SalvarConfiguracao(ConfiguracaoSistema novaConfig) => _configCtrl.SalvarConfiguracao(novaConfig);
    public Task<DiagnosticoConexaoDownloader> TestarConexaoQbAsync(CancellationToken ct = default) => _configCtrl.TestarConexaoQbAsync(ct);
    public Task<DiagnosticoConexaoDownloader> TestarConexaoQbAsync(ConfiguracaoSistema configTransitoria, CancellationToken ct = default) => _configCtrl.TestarConexaoQbAsync(configTransitoria, ct);
    public Task<(bool Iniciado, string Mensagem)> IniciarQbGerenciadoAsync(CancellationToken ct = default) => _configCtrl.IniciarQbGerenciadoAsync(ct);
    public string ObterNivelLog() => _configCtrl.ObterNivelLog();
    public void DefinirNivelLog(string nivel) => _configCtrl.DefinirNivelLog(nivel);
    public bool AbrirUrl(string url) => _configCtrl.AbrirUrl(url);
    public bool AbrirPastaLogs() => _configCtrl.AbrirPastaLogs();
    public bool AbrirPastaBanco() => _configCtrl.AbrirPastaBanco();
    public bool AbrirPastaCache() => _configCtrl.AbrirPastaCache();
    public DiagnosticoAmbienteDto ColetarDiagnosticoAmbiente() => _configCtrl.ColetarDiagnosticoAmbiente();
    public ResultadoLimpezaCacheDevDto LimparCachesTemporadaESinopses() => _configCtrl.LimparCachesTemporadaESinopses();
    public IReadOnlyList<string> ObterLogsRecentes() { lock (_logsLock) { return _logs.ToArray(); } }

    private void RecarregarExtrasIntegracoes(
        ConfiguracaoSistema cfgAnt,
        ConfiguracaoSistema novaCfg,
        IDownloaderPort? novoDl,
        IPostProcessorPort? novoPp,
        ReconciliadorBatchLocalService reconciliador,
        SubstituicaoPtService substituicaoPt,
        CatalogoWatchlistService catalogoSrv,
        PipelineEpisodiosService pipeline,
        SelecaoManualReleaseService selecaoManual)
    {
        if (!string.IsNullOrWhiteSpace(novaCfg.LibraryDir))
        {
            reconciliador.DefinirLibraryDir(novaCfg.LibraryDir);
            substituicaoPt.DefinirLibraryDir(novaCfg.LibraryDir);
        }
        reconciliador.DefinirTempDownloadsDir(novaCfg.TempDownloadsDir);
        substituicaoPt.DefinirTempDownloadsDir(novaCfg.TempDownloadsDir);
        if (novoDl is not null)
        {
            reconciliador.DefinirDownloader(novoDl);
            substituicaoPt.DefinirDownloader(novoDl);
        }
        if (novoPp is not null)
        {
            reconciliador.DefinirPostProcessor(novoPp);
        }
        _fileLogger.DefinirPastaLogs(novaCfg.LogDir);

        var (novoCover, novoMeta, novoIdx) = _factory.RecarregarIntegracoesSeAlteradas(
            cfgAnt, novaCfg, _coverCache, _anilist, _nyaa);
        if (novoCover is not null) { _coverCache = novoCover; }
        if (novoMeta is not null)
        {
            var metaAntigo = _anilist;
            _anilist = novoMeta;
            catalogoSrv.DefinirMetadata(novoMeta);
            _catalogoCtrl.DefinirMetadata(novoMeta);
            AceAdapterFactory.AgendarDescarteSeguro(null, metaAntigo);
        }
        if (novoIdx is not null)
        {
            var idxAntigo = _nyaa;
            _nyaa = novoIdx;
            pipeline.DefinirIndexer(novoIdx);
            substituicaoPt.DefinirIndexer(novoIdx);
            selecaoManual.DefinirIndexer(novoIdx);
            AceAdapterFactory.AgendarDescarteSeguro(null, idxAntigo);
        }
    }

    private async Task<bool> AtualizarSaudeQbAsync(CancellationToken ct)
    {
        var diag = await GerenciadorQBittorrentService
            .DiagnosticarDownloaderAlvoAsync(_configCtrl.DownloaderAtivo, _configCtrl.ConfigAtual.QbUrl, ct)
            .ConfigureAwait(false);
        _qbDiagCache = diag;
        _qbOnlineCache = diag.Ok;
        return diag.Ok;
    }

    private void NotificarAtualizacao() => EstadoAtualizado?.Invoke();

    private void ProcessarEvento(AppEvent evt)
    {
        switch (evt)
        {
            case Ace.Services.LogEmitido log: RegistrarLog($"[{log.Nivel}] {log.Mensagem}"); break;
            case Ace.Services.CicloConcluido ciclo:
                ciclo.Resumo.TryGetValue("buscados", out var b);
                ciclo.Resumo.TryGetValue("processados", out var p);
                CicloConcluido?.Invoke((b, p));
                NotificarAtualizacao();
                break;
            case WatchlistAlterada: NotificarAtualizacao(); break;
            case EpisodioAtualizado epEvt:
                var deveNotificar = false;
                if (epEvt.Episodio.Status == EpisodeStatus.ProntoParaAssistir)
                {
                    lock (_notificadosLock) { deveNotificar = _episodiosNotificados.Add(epEvt.Episodio.EpisodeId); }
                }
                if (deveNotificar)
                {
                    _notification?.Notificar("Episódio pronto para assistir", $"Ep. {epEvt.Episodio.EpisodeNumber:G} pronto na Biblioteca ({epEvt.Episodio.FonteLegenda}).");
                }
                NotificarAtualizacao();
                break;
        }
    }

    private void RegistrarLog(string mensagem)
    {
        var linha = $"{DateTime.Now:HH:mm:ss} {mensagem}";
        _fileLogger.RegistrarLinha(linha);
        lock (_logsLock)
        {
            _logs.Add(linha);
            if (_logs.Count > 400) { _logs.RemoveAt(0); }
        }
        LogEmitido?.Invoke(linha);
    }
}
