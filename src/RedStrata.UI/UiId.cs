using System;

namespace RedStrata.UI;

/// <summary>
/// Name of a widget. It must stay the same from frame to frame and be unique among the widgets on the screen: it says which slider is dragged
/// and which text field has the focus. For list rows, use one name and the row index.
/// </summary>
public readonly struct UiId : IEquatable<UiId>
{
    private readonly string? _name;
    private readonly int _index;

    public UiId(string name, int index = 0)
    {
        ArgumentNullException.ThrowIfNull(name);
        _name = name;
        _index = index;
    }

    public static implicit operator UiId(string name) => new(name);

    public static bool operator ==(UiId left, UiId right) => left.Equals(right);

    public static bool operator !=(UiId left, UiId right) => !left.Equals(right);

    public bool Equals(UiId other) => _index == other._index && string.Equals(_name, other._name, StringComparison.Ordinal);

    public override bool Equals(object? obj) => obj is UiId other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(_name, _index);

    public override string ToString() => _index == 0 ? _name ?? "" : $"{_name}#{_index}";
}
