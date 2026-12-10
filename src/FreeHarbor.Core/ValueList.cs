using System.Collections;

namespace FreeHarbor.Core;

/// <summary>A read-only list equal to another holding equal items in the same order (DD373).</summary>
/// <typeparam name="T">The item type.</typeparam>
/// <remarks>
/// <para><b>Why the rows need it.</b> A record compares a list member by reference, and every row
/// type here builds its lists fresh on each refresh, so the window's <c>LiveRows</c> value check, which
/// exists so an unchanged row keeps its item, never found one: each engine event replaced every row,
/// and the Images page lost the selection Save works on. Building the lists as this type gives each
/// record's generated Equals the value semantics it was assumed to have, without a hand-written
/// Equals per row type that the next added member would silently fall out of.</para>
/// </remarks>
public sealed class ValueList<T> : IReadOnlyList<T>, IEquatable<ValueList<T>>
{
    private readonly T[] _items;

    /// <summary>Hold these items.</summary>
    /// <param name="items">The items, copied.</param>
    public ValueList(IEnumerable<T> items) => _items = [.. items ?? []];

    /// <summary>No items.</summary>
    public static ValueList<T> Empty { get; } = new([]);

    /// <inheritdoc/>
    public T this[int index] => _items[index];

    /// <inheritdoc/>
    public int Count => _items.Length;

    /// <inheritdoc/>
    public IEnumerator<T> GetEnumerator() => ((IEnumerable<T>)_items).GetEnumerator();

    /// <inheritdoc/>
    IEnumerator IEnumerable.GetEnumerator() => _items.GetEnumerator();

    /// <inheritdoc/>
    public bool Equals(ValueList<T>? other) =>
        other is not null && _items.AsSpan().SequenceEqual(other._items, EqualityComparer<T>.Default);

    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is ValueList<T> other && Equals(other);

    /// <inheritdoc/>
    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (var item in _items)
        {
            hash.Add(item);
        }

        return hash.ToHashCode();
    }
}

/// <summary>Building a <see cref="ValueList{T}"/>.</summary>
public static class ValueList
{
    /// <summary>The items, as a list that compares by value.</summary>
    /// <typeparam name="T">The item type.</typeparam>
    /// <param name="items">The items.</param>
    /// <returns>The list.</returns>
    public static ValueList<T> ToValueList<T>(this IEnumerable<T> items) => new(items);
}
