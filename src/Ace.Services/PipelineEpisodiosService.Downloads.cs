using Ace.Domain;

namespace Ace.Services;

/// <summary>Monitoramento de progresso, conclusão de downloads, recuperação e disparo de legendas.</summary>
public sealed partial class PipelineEpisodiosService
{
    public async Task<double> ObterProgressoDownloadAsync(TrackedEpisode ep, CancellationToken ct = default)
    {
        if (ep.Status != EpisodeStatus.Baixando || string.IsNullOrWhiteSpace(ep.TorrentHash))
        {
            return 0.0;
        }
        try
        {
            var st = await _downloader.ObterStatusTorrentAsync(ep.TorrentHash, ct).ConfigureAwait(false);
            return st is null ? 0.0 : Math.Clamp(st.Progress, 0.0, 1.0);
        }
        catch
        {
            return 0.0;
        }
    }

    public async Task<Dictionary<string, double>> ObterProgressosDownloadAsync(
        IReadOnlyList<TrackedEpisode> episodios,
        CancellationToken ct = default)
    {
        var baixando = episodios
            .Where(e => e.Status == EpisodeStatus.Baixando && !string.IsNullOrWhiteSpace(e.TorrentHash))
            .ToList();
        if (baixando.Count == 0)
        {
            return [];
        }

        try
        {
            var hashes = baixando.Select(e => e.TorrentHash!).Distinct(StringComparer.OrdinalIgnoreCase);
            var mapa = await _downloader.ObterStatusTorrentsEmLoteAsync(hashes, ct).ConfigureAwait(false);
            var resultado = new Dictionary<string, double>(StringComparer.Ordinal);
            foreach (var ep in baixando)
            {
                var key = ep.TorrentHash!.Trim().ToLowerInvariant();
                resultado[ep.EpisodeId] = mapa.TryGetValue(key, out var info)
                    ? Math.Clamp(info.Progress, 0.0, 1.0)
                    : 0.0;
            }
            return resultado;
        }
        catch
        {
            var fallback = new Dictionary<string, double>(StringComparer.Ordinal);
            foreach (var ep in baixando)
            {
                fallback[ep.EpisodeId] = await ObterProgressoDownloadAsync(ep, ct).ConfigureAwait(false);
            }
            return fallback;
        }
    }

    public Task<List<TrackedEpisode>> ProcessarDownloadsELegendasAsync(CancellationToken ct = default) =>
        ProcessarDownloadsELegendasAsync(agoraUtc: null, ct);

    public async Task<List<TrackedEpisode>> ProcessarDownloadsELegendasAsync(
        DateTimeOffset? agoraUtc,
        CancellationToken ct = default)
    {
        var refUtc = (agoraUtc ?? DateTimeOffset.UtcNow).ToUniversalTime();
        var processadosIds = new HashSet<string>(StringComparer.Ordinal);
        var processados = await _auditoria.AuditarEReprocessarAsync(
            processadosIds,
            (ep, raw, token) => _processadorLegendas.ExecutarAsync(ep, raw, true, false, refUtc, token),
            ct).ConfigureAwait(false);

        var aliasesPorObra = _repo.ListarAliasesAgrupados();

        foreach (var ep in _repo.ListarEpisodios(status: EpisodeStatus.TraduzindoLegenda))
        {
            if (processadosIds.Contains(ep.EpisodeId))
            {
                continue;
            }

            var recuperado = await RetomarOuCurarTraduzindoLegendaAsync(ep, refUtc, processadosIds, aliasesPorObra, ct)
                .ConfigureAwait(false);
            if (recuperado is not null)
            {
                processados.Add(recuperado);
            }
        }

        var hashesPrioVistos = new HashSet<(int Aid, string Hash)>();
        var baixandoOrdenados = _repo.ListarEpisodios(status: EpisodeStatus.Baixando)
            .OrderBy(e => e.AnilistId)
            .ThenBy(e => e.EpisodeNumber);

        foreach (var ep in baixandoOrdenados)
        {
            if (processadosIds.Contains(ep.EpisodeId) || string.IsNullOrWhiteSpace(ep.TorrentHash))
            {
                continue;
            }
            var chavePrio = (ep.AnilistId, ep.TorrentHash);
            if (hashesPrioVistos.Add(chavePrio))
            {
                await CoordenadorBatchesService.SincronizarPrioridadesSeletivasAsync(
                    _repo, _downloader, ep.AnilistId, ep.TorrentHash, ct).ConfigureAwait(false);
            }

            var obra = _repo.ObterObra(ep.AnilistId);
            var aliasesObra = aliasesPorObra.TryGetValue(ep.AnilistId, out var a) ? a : [];
            var seasonNum = CoordenadorBatchesService.ObterTemporadaObra(_repo, obra, aliasesObra);
            var recapPolicy = obra?.Profile.RecapPolicy ?? RecapPolicy.Ignorar;
            if (!await _downloader.EstaConcluidoParaProcessamentoAsync(ep.TorrentHash, ep.EpisodeNumber, ct)
                .ConfigureAwait(false))
            {
                continue;
            }

            var rawPath = await _downloader.ObterArquivoEpisodioAsync(
                ep.TorrentHash, ep.EpisodeNumber, seasonNum, ct, recapPolicy).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(rawPath))
            {
                continue;
            }

            var epTrad = ep with
            {
                Status = EpisodeStatus.TraduzindoLegenda,
                RawFilePath = rawPath,
                RetryCount = 0,
                LastAttemptAtUtc = null,
                ErrorMessage = null,
            };
            var salvoTrad = PersistenciaEpisodioHelper.SalvarPosIoPreservandoEstado(_repo, epTrad);
            if (salvoTrad is null)
            {
                continue;
            }
            processadosIds.Add(ep.EpisodeId);
            processados.Add(await _processadorLegendas.ExecutarAsync(salvoTrad, rawPath, true, false, refUtc, ct)
                .ConfigureAwait(false));
        }

        return processados;
    }

    private async Task<TrackedEpisode?> RetomarOuCurarTraduzindoLegendaAsync(
        TrackedEpisode ep,
        DateTimeOffset refUtc,
        HashSet<string> processadosIds,
        IReadOnlyDictionary<int, IReadOnlyList<string>> aliasesPorObra,
        CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(ep.RawFilePath) && _fs.ArquivoExiste(ep.RawFilePath))
        {
            if (!PoliticaBackoffBusca.PodeTentarTraducaoAutomatica(ep, refUtc))
            {
                return null;
            }
            processadosIds.Add(ep.EpisodeId);
            return await _processadorLegendas.ExecutarAsync(ep, ep.RawFilePath, true, false, refUtc, ct)
                .ConfigureAwait(false);
        }

        var obra = _repo.ObterObra(ep.AnilistId);
        if (!string.IsNullOrWhiteSpace(ep.TorrentHash))
        {
            var aliasesObra = aliasesPorObra.TryGetValue(ep.AnilistId, out var a) ? a : [];
            var seasonNum = CoordenadorBatchesService.ObterTemporadaObra(_repo, obra, aliasesObra);
            var recapPolicy = obra?.Profile.RecapPolicy ?? RecapPolicy.Ignorar;
            string? candRaw = null;
            try
            {
                candRaw = await _downloader.ObterArquivoEpisodioAsync(
                    ep.TorrentHash, ep.EpisodeNumber, seasonNum, ct, recapPolicy).ConfigureAwait(false);
            }
            catch
            {
                candRaw = null;
            }

            if (!string.IsNullOrWhiteSpace(candRaw) && _fs.ArquivoExiste(candRaw))
            {
                var epAtualizado = ep with { RawFilePath = candRaw };
                _repo.SalvarEpisodio(epAtualizado);
                if (!PoliticaBackoffBusca.PodeTentarTraducaoAutomatica(epAtualizado, refUtc))
                {
                    return null;
                }
                processadosIds.Add(ep.EpisodeId);
                return await _processadorLegendas.ExecutarAsync(epAtualizado, candRaw, true, false, refUtc, ct)
                    .ConfigureAwait(false);
            }
        }

        var restaurado = RetradutorLegendasService.RestaurarBackupLegendaErradaSeExistir(
            ep, obra?.CanonicalTitle, _libraryDir, _fs);
        if (string.IsNullOrWhiteSpace(restaurado)
            && !string.IsNullOrWhiteSpace(ep.ProcessedFilePath)
            && _fs.ArquivoExiste(ep.ProcessedFilePath)
            && _fs.ObterTamanhoArquivo(ep.ProcessedFilePath) > 0)
        {
            restaurado = ep.ProcessedFilePath;
        }

        if (!string.IsNullOrWhiteSpace(restaurado))
        {
            var epRestaurado = ep with
            {
                Status = ep.IsWatched ? EpisodeStatus.Assistido : EpisodeStatus.ProntoParaAssistir,
                ProcessedFilePath = restaurado,
                RetryCount = 0,
                LastAttemptAtUtc = null,
                ErrorMessage = null,
            };
            _repo.SalvarEpisodio(epRestaurado);
            processadosIds.Add(ep.EpisodeId);
            return epRestaurado;
        }

        var epErro = ep with
        {
            Status = EpisodeStatus.AtrasadoOuErro,
            RawFilePath = null,
            LastAttemptAtUtc = Formatadores.FormatarIsoUtc(refUtc),
            ErrorMessage = "Tradução interrompida e arquivo bruto indisponível.",
        };
        _repo.SalvarEpisodio(epErro);
        processadosIds.Add(ep.EpisodeId);
        return epErro;
    }
}
