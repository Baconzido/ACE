using System.Text.Json;
using System.Text.RegularExpressions;
using Ace.Domain;
using Ace.Ports;

namespace Ace.Adapters.Persistence;

/// <summary>Armazenamento local em memória e disco (temporada_cache.json) do catálogo sazonal.</summary>
public sealed class SeasonCacheStore : ISeasonCachePort
{
    private static readonly HashSet<string> EstacoesValidas = new(StringComparer.Ordinal)
    {
        "WINTER",
        "SPRING",
        "SUMMER",
        "FALL",
    };

    private static readonly Regex ReArquivoCacheTemporada = new(
        @"^(?:temporada_cache(?:_(?:WINTER|SPRING|SUMMER|FALL)_\d{4})?|season_[A-Za-z0-9_]+)\.json(?:\.[A-Za-z0-9]+)?(?:\.tmp)?$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private const int AnoMinimoValido = 1950;
    private const int AnoMaximoValido = 2100;

    private readonly string? _cacheFilePath;
    private readonly Dictionary<int, SeasonCatalogEntry> _itens = [];
    private readonly Dictionary<(string Season, int Year), List<SeasonCatalogEntry>> _temporadas = [];
    private readonly Lock _sync = new();
    private string _capasDir;

    public SeasonCacheStore(string? cacheFilePath = null, string? capasDir = null)
    {
        _cacheFilePath = cacheFilePath;
        _capasDir = capasDir ?? AcePaths.ObterCapasDirPadrao();
    }

    public void DefinirCapasDir(string capasDir)
    {
        lock (_sync)
        {
            _capasDir = capasDir;
        }
    }

    public string? ResolverCaminhoCache(string? season = null, int? year = null)
    {
        var (estacaoNorm, anoNorm) = NormalizarEValidarFiltro(season, year);
        if (!string.IsNullOrEmpty(_cacheFilePath) && estacaoNorm is null && !anoNorm.HasValue)
        {
            return _cacheFilePath;
        }
        if (estacaoNorm is not null && anoNorm.HasValue)
        {
            var nome = $"temporada_cache_{estacaoNorm}_{anoNorm.Value}.json";
            if (!string.IsNullOrEmpty(_capasDir))
            {
                return Path.Combine(_capasDir, nome);
            }
            if (!string.IsNullOrEmpty(_cacheFilePath))
            {
                var pasta = Path.GetDirectoryName(Path.GetFullPath(_cacheFilePath)) ?? ".";
                return Path.Combine(pasta, nome);
            }
            return null;
        }
        if (!string.IsNullOrEmpty(_cacheFilePath))
        {
            return _cacheFilePath;
        }
        return !string.IsNullOrEmpty(_capasDir) ? Path.Combine(_capasDir, "temporada_cache.json") : null;
    }

    public SeasonCatalogEntry? Obter(int anilistId)
    {
        lock (_sync)
        {
            return _itens.GetValueOrDefault(anilistId);
        }
    }

    public void Registrar(IEnumerable<SeasonCatalogEntry> itens)
    {
        lock (_sync)
        {
            foreach (var item in itens)
            {
                _itens[item.AnilistId] = item;
            }
        }
    }

    public void Salvar(IEnumerable<SeasonCatalogEntry> itens, string? season = null, int? year = null)
    {
        var (estacaoNorm, anoNorm) = NormalizarEValidarFiltro(season, year);
        var lista = itens.ToList();
        lock (_sync)
        {
            if (estacaoNorm is not null && anoNorm.HasValue)
            {
                var chave = (estacaoNorm, anoNorm.Value);
                _temporadas[chave] = lista;
                var caminhoTemp = ResolverCaminhoCache(chave.Item1, chave.Item2);
                if (!string.IsNullOrEmpty(caminhoTemp))
                {
                    GravarJson(caminhoTemp, lista);
                }

                var (estAtual, anoAtual) = Formatadores.ObterEstacaoEAnoAtuais(uppercase: true);
                if (chave != (estAtual, anoAtual))
                {
                    return;
                }
            }

            var caminho = ResolverCaminhoCache();
            if (!string.IsNullOrEmpty(caminho))
            {
                GravarJson(caminho, lista);
            }
        }
    }

    public IReadOnlyList<SeasonCatalogEntry> Carregar(
        IReadOnlySet<int> idsSeguidos,
        string? season = null,
        int? year = null)
    {
        var (estacaoNorm, anoNorm) = NormalizarEValidarFiltro(season, year);
        lock (_sync)
        {
            if (estacaoNorm is not null && anoNorm.HasValue)
            {
                var chave = (estacaoNorm, anoNorm.Value);
                if (_temporadas.TryGetValue(chave, out var emMemoria) && emMemoria.Count > 0)
                {
                    return HidratarLista(emMemoria, idsSeguidos);
                }
            }

            var caminho = ResolverCaminhoCache(estacaoNorm, anoNorm);
            if (string.IsNullOrEmpty(caminho) || !File.Exists(caminho))
            {
                return [];
            }

            try
            {
                var brutos = JsonSerializer.Deserialize<List<SeasonCatalogEntry>>(File.ReadAllText(caminho));
                if (brutos is null)
                {
                    return [];
                }
                var hidratados = HidratarLista(brutos, idsSeguidos);
                if (estacaoNorm is not null && anoNorm.HasValue && hidratados.Count > 0)
                {
                    _temporadas[(estacaoNorm, anoNorm.Value)] = hidratados;
                }
                return hidratados;
            }
            catch
            {
                return [];
            }
        }
    }

    public IReadOnlyDictionary<string, int> LimparDisco()
    {
        lock (_sync)
        {
            var caminhosJson = new List<string>();
            var caminhoPrincipal = ResolverCaminhoCache();
            if (!string.IsNullOrEmpty(caminhoPrincipal))
            {
                caminhosJson.Add(caminhoPrincipal);
                caminhosJson.Add($"{caminhoPrincipal}.tmp");
            }

            ColetarJsonsDeCacheTemporada(caminhosJson);
            var cacheRemovido = RemoverArquivosJson(caminhosJson);

            _itens.Clear();
            _temporadas.Clear();

            return new Dictionary<string, int>(StringComparer.Ordinal)
            {
                ["capas_removidas"] = 0,
                ["cache_temporada_removido"] = cacheRemovido,
            };
        }
    }

    private static (string? Season, int? Year) NormalizarEValidarFiltro(string? season, int? year)
    {
        string? estacaoNorm = null;
        if (season is not null)
        {
            estacaoNorm = season.Trim().ToUpperInvariant();
            if (!EstacoesValidas.Contains(estacaoNorm))
            {
                throw new ArgumentOutOfRangeException(
                    nameof(season),
                    season,
                    "Estação inválida. Valores aceitos: WINTER, SPRING, SUMMER, FALL.");
            }
        }

        if (year.HasValue && (year.Value < AnoMinimoValido || year.Value > AnoMaximoValido))
        {
             throw new ArgumentOutOfRangeException(
                nameof(year),
                year.Value,
                $"Ano fora da faixa válida ({AnoMinimoValido}..{AnoMaximoValido}).");
        }

        return (estacaoNorm, year);
    }

    private List<SeasonCatalogEntry> HidratarLista(
        IEnumerable<SeasonCatalogEntry> brutos,
        IReadOnlySet<int> idsSeguidos)
    {
        var resultado = new List<SeasonCatalogEntry>();
        foreach (var item in brutos)
        {
            var capaLocal = item.CoverLocalPath;
            if (!string.IsNullOrEmpty(capaLocal) && !File.Exists(capaLocal))
            {
                capaLocal = null;
            }
            if (string.IsNullOrEmpty(capaLocal) && !string.IsNullOrEmpty(_capasDir))
            {
                var cand = Path.Combine(_capasDir, $"{item.AnilistId}.jpg");
                if (File.Exists(cand))
                {
                    capaLocal = cand;
                }
            }

            var entry = item with
            {
                IsTracked = idsSeguidos.Contains(item.AnilistId),
                CoverLocalPath = capaLocal,
            };
            _itens[entry.AnilistId] = entry;
            resultado.Add(entry);
        }
        return resultado;
    }

    private void ColetarJsonsDeCacheTemporada(List<string> caminhosJson)
    {
        var pastas = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrEmpty(_capasDir) && Directory.Exists(_capasDir))
        {
            pastas.Add(Path.GetFullPath(_capasDir));
        }
        if (!string.IsNullOrEmpty(_cacheFilePath))
        {
            var pastaExplicita = Path.GetDirectoryName(Path.GetFullPath(_cacheFilePath));
            if (!string.IsNullOrEmpty(pastaExplicita) && Directory.Exists(pastaExplicita))
            {
                pastas.Add(pastaExplicita);
            }
        }

        foreach (var pasta in pastas)
        {
            foreach (var arq in Directory.EnumerateFiles(pasta))
            {
                var nome = Path.GetFileName(arq);
                if (ReArquivoCacheTemporada.IsMatch(nome))
                {
                    caminhosJson.Add(arq);
                }
            }
        }
    }

    private static int RemoverArquivosJson(IEnumerable<string> caminhos)
    {
        var removidos = 0;
        var vistos = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var caminho in caminhos)
        {
            if (string.IsNullOrEmpty(caminho))
            {
                continue;
            }
            var abs = Path.GetFullPath(caminho);
            if (!vistos.Add(abs))
            {
                continue;
            }
            if (TentarRemover(abs))
            {
                removidos++;
            }
        }
        return removidos;
    }

    private static void GravarJson(string caminho, IReadOnlyList<SeasonCatalogEntry> itens)
    {
        var abs = Path.GetFullPath(caminho);
        var tmp = $"{abs}.{Guid.NewGuid():N}.tmp";
        try
        {
            var pasta = Path.GetDirectoryName(abs);
            if (!string.IsNullOrEmpty(pasta))
            {
                Directory.CreateDirectory(pasta);
            }
            File.WriteAllText(tmp, JsonSerializer.Serialize(itens));
            File.Move(tmp, abs, overwrite: true);
        }
        catch
        {
            // Escrita best-effort no cache de temporada.
        }
        finally
        {
            TentarRemover(tmp);
        }
    }

    private static bool TentarRemover(string caminho)
    {
        try
        {
            if (!File.Exists(caminho))
            {
                return false;
            }
            File.Delete(caminho);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
