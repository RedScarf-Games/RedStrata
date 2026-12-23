using System;

namespace RedStrata.Core.Mathematics;

/// <summary>
/// Vertical fixed-point measure in 1/256 m. Used for surface heights, span bounds and fluid levels.
/// Integer arithmetic keeps terrain identical on every platform.
/// </summary>
public readonly struct Fixed : IEquatable<Fixed>, IComparable<Fixed>
{
    public const int UnitsPerMetre = 256;
    public const int Shift = 8;

    public readonly int Raw;

    public Fixed(int raw) => Raw = raw;

    public static Fixed Zero => default;
    public static Fixed OneMetre => new(UnitsPerMetre);

    public static Fixed FromCells(int metres) => new(metres << Shift);

    /// <summary>Rounds to the nearest unit (ties away from zero) using exact double arithmetic.</summary>
    public static Fixed FromMetres(double metres) => new((int)Math.Round(metres * UnitsPerMetre, MidpointRounding.AwayFromZero));

    public double Metres => Raw / (double)UnitsPerMetre;

    /// <summary>The cell (whole metre) containing this level; correct for negative values.</summary>
    public int FloorCell => Raw >> Shift;

    /// <summary>Smallest whole cell index at or above this level.</summary>
    public int CeilCell => (Raw + UnitsPerMetre - 1) >> Shift;

    public static Fixed operator +(Fixed a, Fixed b) => new(a.Raw + b.Raw);
    public static Fixed operator -(Fixed a, Fixed b) => new(a.Raw - b.Raw);
    public static bool operator <(Fixed a, Fixed b) => a.Raw < b.Raw;
    public static bool operator >(Fixed a, Fixed b) => a.Raw > b.Raw;
    public static bool operator <=(Fixed a, Fixed b) => a.Raw <= b.Raw;
    public static bool operator >=(Fixed a, Fixed b) => a.Raw >= b.Raw;
    public static bool operator ==(Fixed a, Fixed b) => a.Raw == b.Raw;
    public static bool operator !=(Fixed a, Fixed b) => a.Raw != b.Raw;

    public static Fixed Min(Fixed a, Fixed b) => a.Raw <= b.Raw ? a : b;
    public static Fixed Max(Fixed a, Fixed b) => a.Raw >= b.Raw ? a : b;

    public int CompareTo(Fixed other) => Raw.CompareTo(other.Raw);
    public bool Equals(Fixed other) => Raw == other.Raw;
    public override bool Equals(object? obj) => obj is Fixed f && f.Raw == Raw;
    public override int GetHashCode() => Raw;
    public override string ToString() => $"{Metres:0.###} m";
}
