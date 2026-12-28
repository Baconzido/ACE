using Ace.Domain;
using Ace.Ports;

namespace Ace.Services;

/// <summary>Encapsula a execução do pós-processador de legendas e persistência do resultado na Biblioteca.</summary>
public sealed class ProcessadorLegendasService
{
    private readonly IRepositoryPort _repo;
    private readonly IFileSystemPort _fs;
    private IPostProcessorPort _postProcessor;
    private string _libraryDir;
    private readonly int _maxTraducaoRetries;

    public ProcessadorLegendasService(
        IRepositoryPort repo,
        IPostProcessorPort postProcessor,
        IFileSystemPort fileSystem,
        string libraryDir,
        int maxTraducaoRetries = PoliticaBackoffBusca.MaximoTentativasTraducao)
    {
        _repo = repo;
        _postProcessor = postProcessor;
        _fs = fileSystem;
        _libraryDir = libraryDir;
        _maxTraducaoRetries = Math.Max(1, maxTraducaoRetries);
    }

    public void DefinirLibraryDir(string novoDir) => _libraryDir = novoDir;

    public void DefinirPostProcessor(IPostProcessorPort postProcessor) => _postProcessor = postProcessor;

    public Task<TrackedEpisode> ExecutarAsync(
        TrackedEpisode ep,
        string rawPath,
        bool skipIfTargetExists = true,
        bool preservarRawExistente = false,
        CancellationToken ct = default) =>
        ExecutarAsync(ep, rawPath, skipIfTargetExists, preservarRawExistente, agoraUtc: null, ct);

    public async Task<TrackedEpisode> ExecutarAsync(
        TrackedEpisode ep,
        string rawPath,
        bool skipIfTargetExists,
        bool preservarRawExistente,
        DateTimeOffset? agoraUtc,
        CancellationToken ct = default)
    {
        var refUtc = (agoraUtc ?? DateTimeOffset.UtcNow).ToUniversalTime();
        var obra = _repo.ObterObra(ep.AnilistId);
        var canonical = obra?.CanonicalTitle ?? $"Anime {ep.AnilistId}";
        var profile = obra?.Profile ?? new SearchProfile();
        var pastaDestino = Path.Combine(_libraryDir, CaminhosPipeline.SanitizarNomePasta(canonical));
        _fs.GarantirDiretorio(pastaDestino);
        var rawParaBanco = preservarRawExistente ? ep.RawFilePath : rawPath;

        var res = await _postProcessor.ProcessarEpisodioAsync(
            new PostProcessRequest(
                InputMkvPath: rawPath,
                OutputDir: pastaDestino,
                CanonicalAnimeTitle: canonical,
                AnilistId: ep.AnilistId,
                TargetLang: profile.TargetSubtitleLang,
                EnableWhisper: profile.EnableWhisper,
                SkipIfTargetExists: skipIfTargetExists,
                Overwrite: true),
            ct).ConfigureAwait(false);

        if (res.SkippedAlreadyExists)
        {
            var destinoCopia = Path.Combine(pastaDestino, Path.GetFileName(rawPath));
            try
            {
                if (!_fs.CriarHardlinkOuCopiar(rawPath, destinoCopia)
                    || !_fs.ArquivoExiste(destinoCopia)
                    || _fs.ObterTamanhoArquivo(destinoCopia) <= 0)
                {
                    return MarcarErroFatal(ep, $"Falha ao vincular/copiar arquivo para a biblioteca: {destinoCopia}", refUtc);
                }
                return SalvarPronto(ep, rawParaBanco, destinoCopia, "ORIGINAL_PT");
            }
            catch (Exception exc)
            {
                return MarcarErroFatal(ep, $"Falha ao copiar arquivo para a biblioteca: {exc.Message}", refUtc);
            }
        }

        if (res.Success)
        {
            var finalPath = string.IsNullOrWhiteSpace(res.OutputVideoPath)
                ? Path.Combine(pastaDestino, Path.GetFileName(rawPath))
                : res.OutputVideoPath;

            if (string.IsNullOrWhiteSpace(finalPath)
                || !_fs.ArquivoExiste(finalPath)
                || _fs.ObterTamanhoArquivo(finalPath) <= 0)
            {
                return RegistrarFalhaTraducao(
                    ep,
                    $"Arquivo final não encontrado na biblioteca: {finalPath}",
                    refUtc);
            }
            return SalvarPronto(ep, rawParaBanco, finalPath, "TDL");
        }

        if (res.ShouldRetry)
        {
            return RegistrarFalhaTraducao(
                ep,
                res.ErrorMessage ?? "Falha temporária na tradução.",
                refUtc);
        }

        return MarcarErroFatal(ep, res.ErrorMessage ?? "Falha no pós-processamento da legenda.", refUtc);
    }

    public TrackedEpisode SalvarPronto(
        TrackedEpisode ep,
        string? rawPath,
        string processedPath,
        string? fonteLegenda = null)
    {
        var fonte = !string.IsNullOrWhiteSpace(fonteLegenda)
            ? fonteLegenda
            : (string.IsNullOrWhiteSpace(ep.FonteLegenda) ? "PENDENTE" : ep.FonteLegenda);

        var final = ep with
        {
            Status = EpisodeStatus.ProntoParaAssistir,
            RawFilePath = rawPath,
            ProcessedFilePath = processedPath,
            FonteLegenda = fonte,
            EmSubstituicao = false,
            RetryCount = 0,
            LastAttemptAtUtc = null,
            ErrorMessage = null,
        };
        return PersistenciaEpisodioHelper.SalvarPosIoPreservandoEstado(_repo, final) ?? final;
    }

    /// <summary>Registra falha de busca no indexador respeitando a janela de sobrevivência de 48 horas.</summary>
    public TrackedEpisode RegistrarFalhaBusca(
        TrackedEpisode ep,
        string mensagem,
        DateTimeOffset agoraUtc)
    {
        var refUtc = agoraUtc.ToUniversalTime();
        var novoRetry = ep.RetryCount + 1;
        var esgotou = PoliticaBackoffBusca.DeveMarcarErroAposFalhaBusca(ep, novoRetry, refUtc);
        var atualizado = ep with
        {
            Status = esgotou ? EpisodeStatus.AtrasadoOuErro : EpisodeStatus.NaJanelaDeBusca,
            RetryCount = novoRetry,
            LastAttemptAtUtc = Formatadores.FormatarIsoUtc(refUtc),
            ErrorMessage = mensagem,
        };
        return PersistenciaEpisodioHelper.SalvarPosIoPreservandoEstado(_repo, atualizado) ?? atualizado;
    }

    /// <summary>Registra falha recuperável do pós-processador de legendas com limite próprio de tentativas.</summary>
    public TrackedEpisode RegistrarFalhaTraducao(
        TrackedEpisode ep,
        string mensagem,
        DateTimeOffset agoraUtc)
    {
        var refUtc = agoraUtc.ToUniversalTime();
        var novoRetry = ep.RetryCount + 1;
        var esgotou = PoliticaBackoffBusca.DeveMarcarErroAposFalhaTraducao(novoRetry, _maxTraducaoRetries);
        var atualizado = ep with
        {
            Status = esgotou ? EpisodeStatus.AtrasadoOuErro : EpisodeStatus.TraduzindoLegenda,
            RetryCount = novoRetry,
            LastAttemptAtUtc = Formatadores.FormatarIsoUtc(refUtc),
            ErrorMessage = mensagem,
        };
        return PersistenciaEpisodioHelper.SalvarPosIoPreservandoEstado(_repo, atualizado) ?? atualizado;
    }

    public TrackedEpisode RegistrarTentativaOuErro(
        TrackedEpisode ep,
        EpisodeStatus statusContinuacao,
        string mensagem,
        DateTimeOffset? agoraUtc = null)
    {
        var refUtc = (agoraUtc ?? DateTimeOffset.UtcNow).ToUniversalTime();
        return statusContinuacao == EpisodeStatus.NaJanelaDeBusca
            ? RegistrarFalhaBusca(ep, mensagem, refUtc)
            : RegistrarFalhaTraducao(ep, mensagem, refUtc);
    }

    public TrackedEpisode MarcarErroFatal(TrackedEpisode ep, string mensagem, DateTimeOffset? agoraUtc = null)
    {
        var refUtc = (agoraUtc ?? DateTimeOffset.UtcNow).ToUniversalTime();
        var atualizado = ep with
        {
            Status = EpisodeStatus.AtrasadoOuErro,
            LastAttemptAtUtc = Formatadores.FormatarIsoUtc(refUtc),
            ErrorMessage = mensagem,
        };
        return PersistenciaEpisodioHelper.SalvarPosIoPreservandoEstado(_repo, atualizado) ?? atualizado;
    }
}
