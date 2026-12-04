namespace Il2CppSystem.Collections.Generic;

// Mirrors the generated wrappers: IReadOnlyList<T> has Item, but its native
// IReadOnlyCollection<T> parent must be reached through TryCast for Count.
public sealed class IReadOnlyList<T>
{
    private readonly T[] _items;
    public IReadOnlyList(params T[] items) { _items=items; }
    public T this[int index]=>_items[index];
    public TCast? TryCast<TCast>() where TCast:class => new IReadOnlyCollection<T>(_items) as TCast;
}
public sealed class IReadOnlyCollection<T>
{
    private readonly T[] _items;
    public IReadOnlyCollection(T[] items) { _items=items; }
    public int Count=>_items.Length;
}
