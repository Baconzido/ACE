using Ace.Presentation;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace Ace.Desktop.Views;

/// <summary>Painel da Watchlist com containers independentes por filtro e atualização in-place por telemetria.</summary>
public sealed partial class WatchlistView : UserControl
{
    private readonly HashSet<int> _animesExpandidos = [];
    private string _assinaturaEstrutural = string.Empty;
    private string _assinaturaTelemetria = string.Empty;
    private MainWindowViewModel? _vm;

    public WatchlistView()
    {
        InitializeComponent();
    }

    public MainWindowViewModel? ViewModel => _vm;

    public void Vincular(MainWindowViewModel vm)
    {
        _vm = vm;
        FaixaResumo.Vincular(vm);
        Sincronizar(vm);
    }

    public void Sincronizar(MainWindowViewModel vm)
    {
        var itens = vm.WatchlistFiltrada.ToArray();
        FaixaResumo.Sincronizar(vm, itens);

        var vazio = itens.Length == 0;
        PainelEstadoVazioWatchlist.IsVisible = vazio;
        PainelAbasWatchlist.IsVisible = !vazio;

        if (vazio)
        {
            TxtVazioTitulo.Text = vm.EstadoVazioWatchlist.Titulo;
            TxtVazioDesc.Text = vm.EstadoVazioWatchlist.Descricao;
            BtnIrParaGrade.IsVisible = vm.EstadoVazioWatchlist.ExibirAcaoGrade;
            _assinaturaEstrutural = string.Empty;
            _assinaturaTelemetria = string.Empty;
            return;
        }

        var modo = vm.AbaAtiva;
        ScrollTodos.IsVisible = modo is not WatchlistState.ModoEmAndamento and not WatchlistState.ModoDownloads;
        ScrollEmAndamento.IsVisible = modo == WatchlistState.ModoEmAndamento;
        ScrollDownloads.IsVisible = modo == WatchlistState.ModoDownloads;

        var assinaturaEstrutural = GerarAssinaturaEstrutural(modo, vm.ExibirAssistidos, vm.TemaAtual, vm.DevMode, itens);
        var assinaturaTelemetria = GerarAssinaturaTelemetria(itens);
        var (scroll, lista) = modo switch
        {
            WatchlistState.ModoEmAndamento => (ScrollEmAndamento, ListaEmAndamento),
            WatchlistState.ModoDownloads => (ScrollDownloads, ListaDownloads),
            _ => (ScrollTodos, ListaTodos),
        };

        if (string.Equals(assinaturaEstrutural, _assinaturaEstrutural, StringComparison.Ordinal))
        {
            if (string.Equals(assinaturaTelemetria, _assinaturaTelemetria, StringComparison.Ordinal))
            {
                return;
            }
            _assinaturaTelemetria = assinaturaTelemetria;
            if (AtualizarBlocosInPlace(lista, itens, modo, vm.ExibirAssistidos))
            {
                return;
            }
        }

        _assinaturaEstrutural = assinaturaEstrutural;
        _assinaturaTelemetria = assinaturaTelemetria;
        var offset = scroll.Offset;
        lista.ItemsSource = itens;
        scroll.Offset = new Vector(offset.X, offset.Y);
    }

    public bool EhBlocoExpandido(int anilistId) => _animesExpandidos.Contains(anilistId);

    public void AlternarBlocoExpandido(int anilistId)
    {
        if (!_animesExpandidos.Add(anilistId)) { _animesExpandidos.Remove(anilistId); }
    }

    public void SolicitarConfirmacao(string mensagem, Func<Task> aoConfirmar)
        => FaixaResumo.SolicitarConfirmacao(mensagem, aoConfirmar);

    public void FocarBusca() => FaixaResumo.FocarBusca();

    public void LimparBusca() => FaixaResumo.LimparBusca();

    private void OnIrParaGradeClick(object? sender, RoutedEventArgs e)
    {
        if (_vm is not null) { _vm.AbaAtiva = "grade"; }
    }

    private static bool AtualizarBlocosInPlace(
        ItemsControl lista,
        IReadOnlyList<TrackedAnimeDto> itens,
        string modo,
        bool exibirAssistidos)
    {
        var porId = itens.ToDictionary(a => a.AnilistId);
        var blocos = lista.GetVisualDescendants().OfType<BlocoAnimeWatchlistView>().ToList();
        if (blocos.Count == 0) { return false; }

        foreach (var bloco in blocos)
        {
            if (bloco.AnilistIdAtual is { } aid && porId.TryGetValue(aid, out var dto))
            {
                bloco.AplicarAtualizacaoInPlace(dto, modo, exibirAssistidos);
            }
        }
        return true;
    }

    private static string GerarAssinaturaEstrutural(
        string modo,
        bool exibirAssistidos,
        string tema,
        bool devMode,
        IReadOnlyList<TrackedAnimeDto> itens)
    {
        var partes = itens.Select(a =>
            $"{a.AnilistId}:{(a.IsCollapsed ? 1 : 0)}:{string.Join(',', a.Episodes.Select(e => e.EpisodeId))}");
        return $"{modo}|{exibirAssistidos}|{tema}|{devMode}|{string.Join('|', partes)}";
    }

    private static string GerarAssinaturaTelemetria(IReadOnlyList<TrackedAnimeDto> itens)
    {
        var partes = itens.Select(a =>
        {
            var eps = string.Join(',', a.Episodes.Select(e =>
                $"{(int)e.Status}:{e.DownloadProgressPercent}:{e.PlaybackPositionMs}:{(e.IsWatched ? 1 : 0)}:{(e.EmSubstituicao ? 1 : 0)}:{e.FonteLegenda}:{e.RetryCount}:{e.ProcessedFilePath?.Length ?? 0}:{e.ErrorMessage?.Length ?? 0}"));
            return $"{a.AnilistId}:{a.DiskUsageBytes}:{a.WatchedDiskBytes}:{a.WatchedCount}:{eps}";
        });
        return string.Join('|', partes);
    }
}
