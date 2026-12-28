using Ace.Domain;
using Ace.Ports;

namespace Ace.Services;

/// <summary>Reconciliação de calendário, limpeza de mídia temporária e cache em memória de temporada.</summary>
public sealed partial class CatalogoWatchlistService
{
    private async Task RemoverMidiaTemporariaObraAsync(int anilistId, TrackedMedia? obra, CancellationToken ct)
    {
        var hashesRemovidos = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var rawsProcessados = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var ep in _repo.ListarEpisodios(anilistId))
        {
            var thNorm = (ep.TorrentHash ?? string.Empty).Trim().ToLowerInvariant();
            var rawNorm = string.IsNullOrWhiteSpace(ep.RawFilePath) ? string.Empty : Path.GetFullPath(ep.RawFilePath);
            var thParaLimpar = !string.IsNullOrEmpty(thNorm) && !hashesRemovidos.Contains(thNorm) ? ep.TorrentHash : null;
            var rawParaLimpar = !string.IsNullOrEmpty(rawNorm) && !rawsProcessados.Contains(rawNorm) ? ep.RawFilePath : null;
            if (thParaLimpar is null && rawParaLimpar is null)
            {
                continue;
            }

            var (limpou, bloqueado) = await LimpezaDownloadsHelper.RemoverTorrentETempSeExclusivoAsync(
                _repo,
                _downloader,
                _fs,
                thParaLimpar ?? ep.TorrentHash,
                rawParaLimpar,
                _libraryDir,
                _tempDownloadsDir,
                ignorarAnilistId: anilistId,
                downloaderJaAcionado: hashesRemovidos.Contains(thNorm),
                ct: ct).ConfigureAwait(false);

            if (!bloqueado && limpou)
            {
                if (!string.IsNullOrEmpty(thNorm))
                {
                    hashesRemovidos.Add(thNorm);
                }
                if (!string.IsNullOrEmpty(rawNorm))
                {
                    rawsProcessados.Add(rawNorm);
                }
            }
        }

        if (obra is not null)
        {
            var raizesTemp = CaminhosPipeline.ListarRaizesTempDownloads(_libraryDir, _tempDownloadsDir);
            var pastaSanitizada = CaminhosPipeline.SanitizarNomePasta(obra.CanonicalTitle);
            foreach (var raiz in raizesTemp)
            {
                LimpezaDownloadsHelper.LimparPastasVaziasTemp(_fs, Path.Combine(raiz, pastaSanitizada), raizesTemp);
            }
        }
    }

    private void AtualizarMetadadosObraSeNecessario(int aid, TrackedMedia obraAtual, SeasonCatalogEntry info)
    {
        if (info.Episodes.HasValue && info.Episodes.Value != obraAtual.TotalEpisodes)
        {
            _repo.SalvarObra(
                aid,
                obraAtual.CanonicalTitle,
                obraAtual.Profile,
                obraAtual.TitleRomaji,
                obraAtual.TitleEnglish ?? info.EnglishTitle,
                obraAtual.TitleNative,
                info.Episodes.Value,
                obraAtual.Studio ?? info.Studio,
                obraAtual.CoverUrl ?? info.CoverUrl,
                obraAtual.CoverLocalPath ?? info.CoverLocalPath);
        }
    }

    private async Task ReconciliarObrasForaDaTemporadaAsync(
        IReadOnlyDictionary<int, TrackedMedia> seguidos,
        IReadOnlySet<int> idsSincronizados,
        CancellationToken ct)
    {
        foreach (var (aid, obraAtual) in seguidos)
        {
            if (idsSincronizados.Contains(aid))
            {
                continue;
            }
            var epsObra = _repo.ListarEpisodios(aid);
            var precisa = epsObra.Any(e =>
                e.Status is EpisodeStatus.AguardandoExibicao or EpisodeStatus.NaJanelaDeBusca or EpisodeStatus.AtrasadoOuErro
                && string.IsNullOrWhiteSpace(e.ProcessedFilePath)
                && string.IsNullOrWhiteSpace(e.TorrentHash));
            if (!precisa)
            {
                continue;
            }

            var cal = await _metadata.ObterCalendarioObraAsync(aid.ToString(), ct).ConfigureAwait(false);
            if (cal is null)
            {
                continue;
            }
            if (cal.Episodes.HasValue && cal.Episodes.Value != obraAtual.TotalEpisodes)
            {
                _repo.SalvarObra(
                    aid,
                    obraAtual.CanonicalTitle,
                    obraAtual.Profile,
                    obraAtual.TitleRomaji,
                    obraAtual.TitleEnglish,
                    obraAtual.TitleNative,
                    cal.Episodes.Value,
                    obraAtual.Studio,
                    obraAtual.CoverUrl,
                    obraAtual.CoverLocalPath);
            }
            if (cal.AiringSchedule.Count == 0)
            {
                continue;
            }

            var slots = cal.AiringSchedule
                .Select(kv => new AiringScheduleSlot(Episode: kv.Key, AiringAtUtc: kv.Value.ToString("O")))
                .ToArray();
            SincronizarEpisodiosCalendario(aid, slots, obraAtual.Profile);
        }
    }

    private void MarcarAnterioresComoAssistidos(int anilistId, int startFromEpisode, int inicioAnterior)
    {
        var agoraUtc = DateTimeOffset.UtcNow;
        foreach (var ep in _repo.ListarEpisodios(anilistId))
        {
            if (ep.EpisodeNumber < startFromEpisode
                && ep.Status is EpisodeStatus.AguardandoExibicao or EpisodeStatus.NaJanelaDeBusca or EpisodeStatus.AtrasadoOuErro)
            {
                _repo.SalvarEpisodio(ep with { Status = EpisodeStatus.Assistido, IsWatched = true, ErrorMessage = null });
            }
            else if (startFromEpisode < inicioAnterior
                && ep.EpisodeNumber >= startFromEpisode
                && ep.EpisodeNumber < inicioAnterior
                && ep.Status == EpisodeStatus.Assistido
                && ep.ProcessedFilePath is null
                && ep.PlaybackPositionMs <= 0)
            {
                var novoSt = Formatadores.EpisodioLiberadoParaBusca(ep.AiringAtUtc, agoraUtc)
                    ? EpisodeStatus.NaJanelaDeBusca
                    : EpisodeStatus.AguardandoExibicao;
                _repo.SalvarEpisodio(ep with { Status = novoSt, IsWatched = false, ErrorMessage = null });
            }
        }
    }

    private void SincronizarEpisodiosCalendario(
        int anilistId,
        IReadOnlyList<AiringScheduleSlot> scheduleNodes,
        SearchProfile profile,
        DateTimeOffset? agoraUtc = null)
    {
        var refUtc = (agoraUtc ?? DateTimeOffset.UtcNow).ToUniversalTime();
        var ehOnDemand = GerenciadorOnDemandService.EhModoOnDemand(profile);
        var ehFaixa = profile.ModoDownload == ModoDownload.Faixa;
        var janela = Math.Max(1, profile.OnDemandJanela);
        var ativosAtuais = ehOnDemand ? GerenciadorOnDemandService.ContarAtivos(_repo.ListarEpisodios(anilistId)) : 0;

        foreach (var node in scheduleNodes)
        {
            if (!node.Episode.HasValue)
            {
                continue;
            }
            double epNum = node.Episode.Value;
            if (Math.Abs((epNum % 1.0) - 0.5) < 1e-9 && profile.RecapPolicy == RecapPolicy.Ignorar)
            {
                continue;
            }

            var dtAiring = node.AiringAt.HasValue
                ? DateTimeOffset.FromUnixTimeSeconds(node.AiringAt.Value)
                : Formatadores.ParseIsoUtc(node.AiringAtUtc);
            if (!dtAiring.HasValue)
            {
                continue;
            }

            var epId = TrackedEpisode.GerarId(anilistId, epNum);
            var isoAiring = dtAiring.Value.ToString("O");
            var liberado = Formatadores.EpisodioLiberadoParaBusca(dtAiring.Value, refUtc);
            var existente = _repo.ObterEpisodio(epId);
            if (existente is not null)
            {
                ReconciliarEpisodioExistente(existente, isoAiring, liberado);
                continue;
            }
            if (ehFaixa && (epNum < Math.Max(1, profile.FaixaInicio) || (profile.FaixaFim.HasValue && epNum > profile.FaixaFim.Value)))
            {
                continue;
            }

            var jaAssistido = epNum < profile.StartFromEpisode;
            if (ehOnDemand && !jaAssistido && liberado)
            {
                if (ativosAtuais >= janela)
                {
                    continue;
                }
                ativosAtuais++;
            }

            var st = jaAssistido
                ? EpisodeStatus.Assistido
                : (liberado ? EpisodeStatus.NaJanelaDeBusca : EpisodeStatus.AguardandoExibicao);

            _repo.SalvarEpisodio(new TrackedEpisode(
                epId, anilistId, epNum, isoAiring, st, IsWatched: jaAssistido));
        }
    }

    private void ReconciliarEpisodioExistente(TrackedEpisode existente, string isoAiring, bool liberado)
    {
        var semMidia = string.IsNullOrWhiteSpace(existente.TorrentHash)
            && string.IsNullOrWhiteSpace(existente.RawFilePath)
            && string.IsNullOrWhiteSpace(existente.ProcessedFilePath)
            && !existente.IsWatched;

        if (!liberado
            && semMidia
            && existente.Status is EpisodeStatus.AguardandoExibicao or EpisodeStatus.NaJanelaDeBusca or EpisodeStatus.AtrasadoOuErro)
        {
            if (existente.AiringAtUtc != isoAiring
                || existente.Status != EpisodeStatus.AguardandoExibicao
                || existente.RetryCount != 0
                || existente.ErrorMessage is not null)
            {
                _repo.SalvarEpisodio(existente with
                {
                    AiringAtUtc = isoAiring,
                    Status = EpisodeStatus.AguardandoExibicao,
                    RetryCount = 0,
                    ErrorMessage = null,
                });
            }
        }
        else if (existente.Status == EpisodeStatus.AguardandoExibicao && existente.AiringAtUtc != isoAiring)
        {
            _repo.SalvarEpisodio(existente with { AiringAtUtc = isoAiring });
        }
    }

    private sealed class SeasonCacheEmMemoria : ISeasonCachePort
    {
        private readonly Dictionary<int, SeasonCatalogEntry> _itens = [];
        private readonly Dictionary<(string Season, int Year), List<SeasonCatalogEntry>> _temporadas = [];
        private List<SeasonCatalogEntry> _ultimaTemporada = [];

        public void DefinirCapasDir(string capasDir) { }

        public SeasonCatalogEntry? Obter(int anilistId) => _itens.GetValueOrDefault(anilistId);

        public void Registrar(IEnumerable<SeasonCatalogEntry> itens)
        {
            foreach (var item in itens)
            {
                _itens[item.AnilistId] = item;
            }
        }

        public void Salvar(IEnumerable<SeasonCatalogEntry> itens, string? season = null, int? year = null)
        {
            var lista = itens.ToList();
            Registrar(lista);
            _ultimaTemporada = lista;
            if (!string.IsNullOrWhiteSpace(season) && year.HasValue)
            {
                _temporadas[(season.Trim().ToUpperInvariant(), year.Value)] = lista;
            }
        }

        public IReadOnlyList<SeasonCatalogEntry> Carregar(
            IReadOnlySet<int> idsSeguidos,
            string? season = null,
            int? year = null)
        {
            var baseList = !string.IsNullOrWhiteSpace(season) && year.HasValue
                ? _temporadas.GetValueOrDefault((season.Trim().ToUpperInvariant(), year.Value), [])
                : _ultimaTemporada;
            return baseList.Select(item => item.ComTracked(idsSeguidos.Contains(item.AnilistId))).ToList();
        }

        public IReadOnlyDictionary<string, int> LimparDisco()
        {
            _itens.Clear();
            _temporadas.Clear();
            _ultimaTemporada.Clear();
            return new Dictionary<string, int>
            {
                ["capas_removidas"] = 0,
                ["cache_temporada_removido"] = 0,
            };
        }
    }
}
