namespace GmodDemo.Parser;

/// <summary>A map from entity index to a value, held in an array (indices are small).</summary>
internal sealed class EntitySlots<T>(int size)
    where T : class
{
    private readonly T?[] _slots = new T?[size];

    public T this[int index]
    {
        get => _slots[index] ?? throw new KeyNotFoundException($"no entity {index}");
        set => _slots[index] = value;
    }

    public bool TryGetValue(int index, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out T? value)
    {
        value = (uint)index < (uint)_slots.Length ? _slots[index] : null;
        return value is not null;
    }

    public bool ContainsKey(int index) => (uint)index < (uint)_slots.Length && _slots[index] is not null;

    public void Remove(int index)
    {
        if ((uint)index < (uint)_slots.Length)
        {
            _slots[index] = null;
        }
    }

    public void Clear() => Array.Clear(_slots);
}

/// <summary>A set of entity indices, held in an array.</summary>
internal sealed class EntityFlags(int size)
{
    private readonly bool[] _flags = new bool[size];

    public void Add(int index) => _flags[index] = true;

    public bool Remove(int index)
    {
        if ((uint)index >= (uint)_flags.Length || !_flags[index])
        {
            return false;
        }

        _flags[index] = false;
        return true;
    }
}
