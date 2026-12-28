using Ace.Domain;

namespace Ace.Services;

/// <summary>Coleta e pontuação de pacotes Batch candidatos via torrents ativos e pastas locais.</summary>
public sealed partial class ReconciliadorBatchLocalService
{
    private async Task<Dictionary<double, (TorrentFileEntry Entry, string? Hash)>> ColetarMapaBatchLocalAsync(
        int anilistId,
        string canonicalTitle,
        int? seasonNum,
        SearchProfile profile,
        string? pastaExtra,
        CancellationToken ct)
    {
        var candidatos = new List<(int Score, string? Hash, IReadOnlyDictionary<double, TorrentFileEntry> Mapa)>();
        candidatos.AddRange(await ColetarCandidatosTorrentsAsync(anilistId, seasonNum, profile, ct).ConfigureAwait(false));
        candidatos.AddRange(ColetarCandidatosDisco(canonicalTitle, seasonNum, profile, pastaExtra));

        var consolidado = new Dictionary<double, (TorrentFileEntry Entry, string? Hash)>();
        foreach (var (_, th, mapa) in candidatos.OrderByDescending(c => c.Score))
        {
            foreach (var (numEp, entry) in mapa)
            {
                consolidado.TryAdd(numEp, (entry, th));
            }
        }
        return consolidado;
    }

    private async Task<List<(int Score, string? Hash, IReadOnlyDictionary<double, TorrentFileEntry> Mapa)>>
        ColetarCandidatosTorrentsAsync(int anilistId, int? seasonNum, SearchProfile profile, CancellationToken ct)
    {
        var candidatos = new List<(int, string?, IReadOnlyDictionary<double, TorrentFileEntry>)>();
        var hashesVistos = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var ep in _repo.ListarEpisodios(anilistId))
        {
            var th = (ep.TorrentHash ?? string.Empty).Trim().ToLowerInvariant();
            if (string.IsNullOrEmpty(th) || !hashesVistos.Add(th))
            {
                continue;
            }

            IReadOnlyList<TorrentFileEntry> arquivos;
            try
            {
                arquivos = await _downloader.ListarArquivosTorrentAsync(th, ct).ConfigureAwait(false);
            }
            catch
            {
                continue;
            }

            if (arquivos.Count < 2)
            {
                continue;
            }

            var prontos = arquivos
                .Where(f => f.Progress >= 1.0 && _fs.ArquivoExiste(f.FullPath) && _fs.ObterTamanhoArquivo(f.FullPath) > 0)
                .ToArray();
            var mapa = BatchFileResolver.MapearEpisodiosDoBatch(prontos, seasonNum, profile.RecapPolicy);
            if (mapa.Count >= 2)
            {
                var relDir = Path.GetDirectoryName(mapa.Values.First().RelativePath);
                var rotulo = string.IsNullOrWhiteSpace(relDir) ? th : relDir;
                candidatos.Add((PontuarPacote(rotulo, mapa.Count, profile), th, mapa));
            }
        }
        return candidatos;
    }

    private List<(int Score, string? Hash, IReadOnlyDictionary<double, TorrentFileEntry> Mapa)> ColetarCandidatosDisco(
        string canonicalTitle,
        int? seasonNum,
        SearchProfile profile,
        string? pastaExtra)
    {
        var pastaAnime = CaminhosPipeline.SanitizarNomePasta(canonicalTitle);
        var raizesBusca = CaminhosPipeline.ListarRaizesTempDownloads(_libraryDir, _tempDownloadsDir)
            .Select(r => Path.Combine(r, pastaAnime))
            .ToList();
        if (!string.IsNullOrWhiteSpace(pastaExtra))
        {
            raizesBusca.Add(Path.GetFullPath(pastaExtra));
        }

        var porPasta = new Dictionary<string, List<TorrentFileEntry>>(StringComparer.OrdinalIgnoreCase);
        var vistos = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var idxLocal = 0;

        foreach (var raiz in raizesBusca)
        {
            if (!_fs.DiretorioExiste(raiz))
            {
                continue;
            }
            foreach (var arq in _fs.ListarArquivosRecursivo(raiz))
            {
                if (!BatchFileResolver.EhArquivoVideo(arq))
                {
                    continue;
                }
                var full = Path.GetFullPath(arq);
                if (!vistos.Add(full))
                {
                    continue;
                }
                var tam = _fs.ObterTamanhoArquivo(full);
                if (tam <= 0)
                {
                    continue;
                }
                var pai = Path.GetDirectoryName(full) ?? raiz;
                if (!porPasta.TryGetValue(pai, out var lista))
                {
                    lista = [];
                    porPasta[pai] = lista;
                }
                var rel = Path.GetRelativePath(raiz, full);
                lista.Add(new TorrentFileEntry(idxLocal++, rel, full, tam, progress: 1.0, priority: 1));
            }
        }

        var candidatos = new List<(int, string?, IReadOnlyDictionary<double, TorrentFileEntry>)>();
        foreach (var (pastaPai, entradas) in porPasta)
        {
            if (entradas.Count < 2)
            {
                continue;
            }
            var mapa = BatchFileResolver.MapearEpisodiosDoBatch(entradas, seasonNum, profile.RecapPolicy);
            if (mapa.Count >= 2)
            {
                var rotulo = Path.GetFileName(pastaPai);
                candidatos.Add((PontuarPacote(rotulo, mapa.Count, profile), null, mapa));
            }
        }
        return candidatos;
    }

    private static int PontuarPacote(string rotulo, int qtdEpisodios, SearchProfile profile)
    {
        var (temPt, temMulti, temDual, engSubOnly, engDubOnly) = ReleaseSanitizacao.ExtrairFlagsIdioma(rotulo);
        var alvoPt = (profile.TargetSubtitleLang ?? string.Empty).Trim().StartsWith("pt", StringComparison.OrdinalIgnoreCase);
        var score = qtdEpisodios * 5;
        if (temPt && alvoPt) { score += 40; }
        else if (temMulti) { score += 30; }
        else if (temDual && !engDubOnly) { score += 5; }
        if (engSubOnly && alvoPt) { score -= 15; }
        if (engDubOnly) { score -= 40; }
        return score;
    }
}
