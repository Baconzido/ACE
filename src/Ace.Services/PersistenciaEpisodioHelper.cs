using Ace.Domain;
using Ace.Ports;

namespace Ace.Services;

/// <summary>Preserva progresso de reprodução e evita gravações órfãs após operações longas de I/O.</summary>
internal static class PersistenciaEpisodioHelper
{
    public static TrackedEpisode? SalvarPosIoPreservandoEstado(
        IRepositoryPort repo,
        TrackedEpisode candidato,
        bool preservarPosicao = true)
    {
        var atual = repo.ObterEpisodio(candidato.EpisodeId);
        if (atual is null)
        {
            return null;
        }

        var watched = atual.IsWatched || candidato.IsWatched;
        var posMs = preservarPosicao
            ? Math.Max(atual.PlaybackPositionMs, candidato.PlaybackPositionMs)
            : candidato.PlaybackPositionMs;
        var durMs = Math.Max(atual.DurationMs, candidato.DurationMs);
        var lastWatched = !string.IsNullOrWhiteSpace(atual.LastWatchedAtUtc)
            ? atual.LastWatchedAtUtc
            : candidato.LastWatchedAtUtc;

        var statusFinal = candidato.Status;
        var erroFinal = candidato.ErrorMessage;
        if (watched)
        {
            statusFinal = EpisodeStatus.Assistido;
            erroFinal = null;
        }
        else if (atual.Status == EpisodeStatus.EmAndamento && candidato.Status == EpisodeStatus.ProntoParaAssistir)
        {
            statusFinal = EpisodeStatus.EmAndamento;
        }

        var mesclado = candidato with
        {
            Status = statusFinal,
            IsWatched = watched,
            PlaybackPositionMs = posMs,
            DurationMs = durMs,
            LastWatchedAtUtc = lastWatched,
            ErrorMessage = erroFinal,
        };
        repo.SalvarEpisodio(mesclado);
        return mesclado;
    }
}
