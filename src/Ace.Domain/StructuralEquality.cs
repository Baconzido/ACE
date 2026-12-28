using System.Collections.ObjectModel;

namespace Ace.Domain;

/// <summary>Utilitários puros para imutabilidade de coleções e igualdade estrutural em records de domínio.</summary>
public static class StructuralEquality
{
    public static IReadOnlyList<T> CongelarLista<T>(IReadOnlyList<T>? origem) =>
        origem is null || origem.Count == 0
            ? Array.Empty<T>()
            : new ReadOnlyCollection<T>([.. origem]);

    public static IReadOnlyDictionary<TKey, TValue> CongelarDicionario<TKey, TValue>(
        IReadOnlyDictionary<TKey, TValue>? origem,
        IEqualityComparer<TKey>? comparer = null)
        where TKey : notnull =>
        origem is null || origem.Count == 0
            ? new ReadOnlyDictionary<TKey, TValue>(new Dictionary<TKey, TValue>(comparer))
            : new ReadOnlyDictionary<TKey, TValue>(new Dictionary<TKey, TValue>(origem, comparer));

    public static bool ListasIguais<T>(IReadOnlyList<T>? a, IReadOnlyList<T>? b)
    {
        if (ReferenceEquals(a, b))
        {
            return true;
        }
        if (a is null || b is null || a.Count != b.Count)
        {
            return false;
        }
        return a.SequenceEqual(b);
    }

    public static int HashLista<T>(IReadOnlyList<T>? lista)
    {
        if (lista is null || lista.Count == 0)
        {
            return 0;
        }
        var hc = new HashCode();
        foreach (var item in lista)
        {
            hc.Add(item);
        }
        return hc.ToHashCode();
    }

    public static bool DicionariosIguais<TKey, TValue>(
        IReadOnlyDictionary<TKey, TValue>? a,
        IReadOnlyDictionary<TKey, TValue>? b,
        IEqualityComparer<TValue>? valueComparer = null)
        where TKey : notnull
    {
        if (ReferenceEquals(a, b))
        {
            return true;
        }
        if (a is null || b is null || a.Count != b.Count)
        {
            return false;
        }
        var cmp = valueComparer ?? EqualityComparer<TValue>.Default;
        foreach (var (chave, valorA) in a)
        {
            if (!b.TryGetValue(chave, out var valorB) || !cmp.Equals(valorA, valorB))
            {
                return false;
            }
        }
        return true;
    }

    public static int HashDicionario<TKey, TValue>(
        IReadOnlyDictionary<TKey, TValue>? dict,
        IEqualityComparer<TKey>? keyComparer = null,
        IEqualityComparer<TValue>? valueComparer = null)
        where TKey : notnull
    {
        if (dict is null || dict.Count == 0)
        {
            return 0;
        }
        var kc = keyComparer ?? EqualityComparer<TKey>.Default;
        var vc = valueComparer ?? EqualityComparer<TValue>.Default;
        var acc = dict.Count;
        foreach (var (chave, valor) in dict)
        {
            var parHash = HashCode.Combine(
                kc.GetHashCode(chave),
                valor is null ? 0 : vc.GetHashCode(valor));
            acc = unchecked(acc + parHash);
        }
        return acc;
    }
}
