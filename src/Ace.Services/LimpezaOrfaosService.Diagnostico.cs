using Ace.Domain;
using Ace.Ports;

namespace Ace.Services;

/// <summary>Diagnóstico deduplicado por inode, mapa de proteção ativa e identificação de torrents órfãos.</summary>
public sealed partial class LimpezaOrfaosService
{
    public async Task<DiagnosticoArmazenamentoDisco> InspecionarDiscoAsync(CancellationToken ct = default)
    {
        var tempPrincipal = CaminhosPipeline.ObterPastaTempDownloads(_libraryDir, tempDownloadsDir: _tempDownloadsDir);
        var raizesTemp = CaminhosPipeline.ListarRaizesTempDownloads(_libraryDir, _tempDownloadsDir);
        var protecao = ColetarProtecaoAtiva();

        var (bytesBib, inodesBib, orfaosBib) = EscanearBiblioteca(_libraryDir, raizesTemp, protecao);
        var (bytesDl, _, bytesHardlinks) = MedirDownloadsDeduplicado(raizesTemp, inodesBib);
        var sobrasTemp = ListarCandidatosSobrasTemp(raizesTemp, protecao);
        var bytesSobras = CalculadoraArmazenamentoInode.CalcularBytesUnicos(_fs, sobrasTemp.Select(s => s.Caminho));
        var qtdAssist = sobrasTemp.Count(s => s.EpisodiosAssistidos.Count > 0);
        var bytesAssist = CalculadoraArmazenamentoInode.CalcularBytesUnicos(
            _fs, sobrasTemp.Where(s => s.EpisodiosAssistidos.Count > 0).Select(s => s.Caminho));
        var qtdOrfTemp = sobrasTemp.Count(s => s.EpisodiosAssistidos.Count == 0);
        var bytesOrfTemp = CalculadoraArmazenamentoInode.CalcularBytesUnicos(
            _fs, sobrasTemp.Where(s => s.EpisodiosAssistidos.Count == 0).Select(s => s.Caminho));
        var bytesOrfBib = CalculadoraArmazenamentoInode.CalcularBytesUnicos(_fs, orfaosBib);
        var hashesOrfaos = await IdentificarTorrentsOrfaosAsync(protecao.HashesAtivos, ct).ConfigureAwait(false);

        var tempLegado = string.IsNullOrWhiteSpace(_libraryDir)
            ? string.Empty
            : CaminhosPipeline.ObterPastaTempDownloadsLegada(_libraryDir);
        var possuiTempLegado = !string.IsNullOrWhiteSpace(tempLegado)
            && !string.Equals(Path.GetFullPath(tempLegado), Path.GetFullPath(tempPrincipal), StringComparison.OrdinalIgnoreCase)
            && _fs.DiretorioExiste(tempLegado);

        var raizVolume = !string.IsNullOrWhiteSpace(_libraryDir) ? _libraryDir : tempPrincipal;
        var bytesLivres = _fs.ObterEspacoLivreBytes(raizVolume);

        return new DiagnosticoArmazenamentoDisco(
            BytesBiblioteca: bytesBib,
            BytesDownloads: bytesDl,
            BytesLivresVolume: bytesLivres,
            QtdSobras: sobrasTemp.Count,
            BytesSobras: bytesSobras,
            QtdTorrentsOrfaos: hashesOrfaos.Count,
            BytesHardlinksCompartilhados: bytesHardlinks,
            PastaBiblioteca: _libraryDir,
            PastaTempDownloads: tempPrincipal,
            QuantidadeSobrasTempAssistidos: qtdAssist,
            BytesSobrasTempAssistidos: bytesAssist,
            QuantidadeOrfaosTemp: qtdOrfTemp,
            BytesOrfaosTemp: bytesOrfTemp,
            QuantidadeOrfaosBiblioteca: orfaosBib.Count,
            BytesOrfaosBiblioteca: bytesOrfBib,
            PossuiTempLegado: possuiTempLegado);
    }

    private ProtecaoAtiva ColetarProtecaoAtiva()
    {
        var obras = _repo.ListarObras();
        var anilistAtivos = obras.Select(o => o.AnilistId).ToHashSet();
        var pastasAtivas = string.IsNullOrWhiteSpace(_libraryDir)
            ? Array.Empty<string>()
            : obras.Select(o => Path.Combine(_libraryDir, CaminhosPipeline.SanitizarNomePasta(o.CanonicalTitle))).ToArray();

        var hashesAtivos = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var caminhosAtivos = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var inodesAtivos = new HashSet<string>(StringComparer.Ordinal);
        var caminhosBib = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var inodesBib = new HashSet<string>(StringComparer.Ordinal);
        var watchedPorTemp = new Dictionary<string, List<TrackedEpisode>>(StringComparer.OrdinalIgnoreCase);

        foreach (var ep in _repo.ListarEpisodios())
        {
            var ativo = !ep.IsWatched && ep.Status != EpisodeStatus.Assistido;
            var procEmTemp = !string.IsNullOrWhiteSpace(ep.ProcessedFilePath)
                && CaminhosPipeline.EstaEmPastaTempDownloads(ep.ProcessedFilePath, _libraryDir, _tempDownloadsDir);

            if ((ativo || procEmTemp) && !string.IsNullOrWhiteSpace(ep.TorrentHash))
            {
                hashesAtivos.Add(ep.TorrentHash.Trim());
            }
            if ((ativo || ep.EmSubstituicao) && !string.IsNullOrWhiteSpace(ep.SubstituicaoTorrentHash))
            {
                hashesAtivos.Add(ep.SubstituicaoTorrentHash.Trim());
            }

            if (ativo || procEmTemp)
            {
                RegistrarCaminhoProtegido(ep.RawFilePath, caminhosAtivos, inodesAtivos);
                RegistrarCaminhoProtegido(ep.ProcessedFilePath, caminhosAtivos, inodesAtivos);
            }

            if (ativo || procEmTemp || anilistAtivos.Contains(ep.AnilistId))
            {
                RegistrarCaminhoProtegido(ep.RawFilePath, caminhosBib, inodesBib);
                RegistrarCaminhoProtegido(ep.ProcessedFilePath, caminhosBib, inodesBib);
            }

            if (!ativo && !procEmTemp && !string.IsNullOrWhiteSpace(ep.RawFilePath))
            {
                var normRaw = Path.GetFullPath(ep.RawFilePath);
                if (!watchedPorTemp.TryGetValue(normRaw, out var lista))
                {
                    lista = [];
                    watchedPorTemp[normRaw] = lista;
                }
                lista.Add(ep);
            }
        }

        return new ProtecaoAtiva(hashesAtivos, caminhosAtivos, inodesAtivos, caminhosBib, inodesBib, pastasAtivas, watchedPorTemp);
    }

    private void RegistrarCaminhoProtegido(string? caminho, ISet<string> caminhos, ISet<string> inodes)
    {
        if (string.IsNullOrWhiteSpace(caminho))
        {
            return;
        }
        var norm = Path.GetFullPath(caminho);
        caminhos.Add(norm);
        if (_fs.ArquivoExiste(norm))
        {
            var inode = _fs.ObterChaveInode(norm);
            if (!string.IsNullOrWhiteSpace(inode))
            {
                inodes.Add(inode);
            }
        }
    }

    private (long TotalBytes, HashSet<string> Inodes, List<string> Orfaos) EscanearBiblioteca(
        string raiz,
        IReadOnlyList<string> raizesTemp,
        ProtecaoAtiva protecao)
    {
        var inodes = new HashSet<string>(StringComparer.Ordinal);
        var orfaos = new List<string>();
        long total = 0;
        if (string.IsNullOrWhiteSpace(raiz))
        {
            return (0, inodes, orfaos);
        }

        foreach (var arq in _fs.ListarArquivosRecursivo(raiz))
        {
            if (raizesTemp.Any(t => CaminhosPipeline.EstaDentroDe(arq, t)))
            {
                continue;
            }
            var chave = CalculadoraArmazenamentoInode.ObterChaveArquivo(_fs, arq);
            if (inodes.Add(chave))
            {
                total += Math.Max(0, _fs.ObterTamanhoArquivo(arq));
            }
            if (!ArquivoBibliotecaProtegido(arq, chave, protecao))
            {
                orfaos.Add(Path.GetFullPath(arq));
            }
        }
        return (total, inodes, orfaos);
    }

    private static bool ArquivoBibliotecaProtegido(string caminho, string chaveInode, ProtecaoAtiva protecao)
    {
        if (!ExtensoesMidiaOrfaos.Contains(Path.GetExtension(caminho)))
        {
            return true;
        }
        var norm = Path.GetFullPath(caminho);
        if (protecao.CaminhosBibProtegidos.Contains(norm) || protecao.InodesBibProtegidos.Contains(chaveInode))
        {
            return true;
        }
        return protecao.PastasObrasAtivas.Any(pasta => CaminhosPipeline.EstaDentroDe(norm, pasta));
    }

    private (long TotalBytes, HashSet<string> Inodes, long BytesHardlinks) MedirDownloadsDeduplicado(
        IReadOnlyList<string> raizes,
        IReadOnlySet<string> inodesBiblioteca)
    {
        var inodes = new HashSet<string>(StringComparer.Ordinal);
        long total = 0;
        long compartilhados = 0;
        foreach (var raiz in raizes)
        {
            foreach (var arq in _fs.ListarArquivosRecursivo(raiz))
            {
                var chave = CalculadoraArmazenamentoInode.ObterChaveArquivo(_fs, arq);
                if (!inodes.Add(chave))
                {
                    continue;
                }
                var tam = Math.Max(0, _fs.ObterTamanhoArquivo(arq));
                total += tam;
                if (inodesBiblioteca.Contains(chave))
                {
                    compartilhados += tam;
                }
            }
        }
        return (total, inodes, compartilhados);
    }

    private List<CandidatoSobraTemp> ListarCandidatosSobrasTemp(IReadOnlyList<string> raizes, ProtecaoAtiva protecao)
    {
        var sobras = new List<CandidatoSobraTemp>();
        foreach (var raiz in raizes)
        {
            foreach (var arq in _fs.ListarArquivosRecursivo(raiz))
            {
                if (ExtensoesIncompletas.Contains(Path.GetExtension(arq)))
                {
                    continue;
                }
                var norm = Path.GetFullPath(arq);
                if (protecao.CaminhosAtivos.Contains(norm))
                {
                    continue;
                }
                var inode = _fs.ObterChaveInode(norm);
                if (!string.IsNullOrWhiteSpace(inode) && protecao.InodesAtivos.Contains(inode))
                {
                    continue;
                }
                var epsWatched = protecao.WatchedPorTempPath.TryGetValue(norm, out var lista)
                    ? (IReadOnlyList<TrackedEpisode>)lista
                    : Array.Empty<TrackedEpisode>();
                if (epsWatched.Any(ep => !string.IsNullOrWhiteSpace(ep.TorrentHash)
                    && protecao.HashesAtivos.Contains(ep.TorrentHash.Trim())))
                {
                    continue;
                }
                sobras.Add(new CandidatoSobraTemp(norm, epsWatched));
            }
        }
        return sobras;
    }

    private async Task<Dictionary<string, HashSet<string>>> IdentificarTorrentsOrfaosAsync(
        IReadOnlySet<string> hashesProtegidos,
        CancellationToken ct)
    {
        var confirmados = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        if (_downloader is null)
        {
            return confirmados;
        }

        var candidatos = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var ep in _repo.ListarEpisodios())
        {
            if (string.IsNullOrWhiteSpace(ep.TorrentHash))
            {
                continue;
            }
            var hash = ep.TorrentHash.Trim();
            if (hashesProtegidos.Contains(hash))
            {
                continue;
            }
            if (!candidatos.TryGetValue(hash, out var ids))
            {
                ids = new HashSet<string>(StringComparer.Ordinal);
                candidatos[hash] = ids;
            }
            ids.Add(ep.EpisodeId);
        }

        if (candidatos.Count > 0)
        {
            var status = await _downloader.ObterStatusTorrentsEmLoteAsync(candidatos.Keys, ct).ConfigureAwait(false);
            foreach (var (hash, ids) in candidatos)
            {
                if (status.ContainsKey(hash))
                {
                    confirmados[hash] = ids;
                }
            }
        }

        if (_downloader is IDownloaderDiagnosticsPort diag)
        {
            var raizesTemp = CaminhosPipeline.ListarRaizesTempDownloads(_libraryDir, _tempDownloadsDir);
            IReadOnlyList<TorrentStatus> todos;
            try
            {
                todos = await diag.ListarTodosTorrentsAsync(ct).ConfigureAwait(false);
            }
            catch
            {
                todos = [];
            }

            foreach (var torrent in todos)
            {
                var hash = (torrent.Hash ?? string.Empty).Trim();
                if (string.IsNullOrEmpty(hash) || hashesProtegidos.Contains(hash) || confirmados.ContainsKey(hash))
                {
                    continue;
                }
                if (!string.IsNullOrWhiteSpace(torrent.SavePath)
                    && raizesTemp.Any(raiz => CaminhosPipeline.EstaDentroDe(torrent.SavePath, raiz)))
                {
                    confirmados[hash] = new HashSet<string>(StringComparer.Ordinal);
                }
            }
        }

        return confirmados;
    }

    private sealed record CandidatoSobraTemp(string Caminho, IReadOnlyList<TrackedEpisode> EpisodiosAssistidos);

    private sealed record ProtecaoAtiva(
        HashSet<string> HashesAtivos,
        HashSet<string> CaminhosAtivos,
        HashSet<string> InodesAtivos,
        HashSet<string> CaminhosBibProtegidos,
        HashSet<string> InodesBibProtegidos,
        string[] PastasObrasAtivas,
        Dictionary<string, List<TrackedEpisode>> WatchedPorTempPath);
}
