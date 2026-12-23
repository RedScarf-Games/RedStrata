using System;

namespace RedStrata.Render.GL;

/// <summary>Atlas layers for the six faces of a cuboid part.</summary>
public readonly record struct CuboidFaceLayers(ushort PosX, ushort NegX, ushort PosY, ushort NegY, ushort PosZ, ushort NegZ);

/// <summary>
/// One box of a <see cref="CuboidModel"/>. All lengths are in model units of 1/16 block.
/// </summary>
/// <param name="SizeX">Box width.</param>
/// <param name="SizeY">Box height.</param>
/// <param name="SizeZ">Box depth.</param>
/// <param name="PivotX">Rotation point X, in model space.</param>
/// <param name="PivotY">Rotation point Y, in model space.</param>
/// <param name="PivotZ">Rotation point Z, in model space.</param>
/// <param name="OffsetX">Min corner X relative to the model origin (feet centre).</param>
/// <param name="OffsetY">Min corner Y relative to the model origin.</param>
/// <param name="OffsetZ">Min corner Z relative to the model origin.</param>
/// <param name="Faces">Atlas layer per face.</param>
/// <param name="Parent">Index of the parent part, or -1 for a root part. A child inherits the parent's pitch.</param>
public readonly record struct CuboidPart(float SizeX, float SizeY, float SizeZ, float PivotX, float PivotY, float PivotZ,
    float OffsetX, float OffsetY, float OffsetZ, CuboidFaceLayers Faces, int Parent);

/// <summary>Placement of one model instance.</summary>
/// <param name="X">Feet X in world metres.</param>
/// <param name="Y">Feet Y in world metres.</param>
/// <param name="Z">Feet Z in world metres.</param>
/// <param name="Yaw">Radians; 0 faces +Z, PI/2 faces +X.</param>
/// <param name="Scale">Uniform scale (1 = 16 model units per block).</param>
/// <param name="Light">Brightness multiplier 0..1.</param>
/// <param name="Flash">Red hurt flash 0..1.</param>
public readonly record struct CuboidPose(double X, double Y, double Z, double Yaw, float Scale, float Light, float Flash);

/// <summary>An articulated set of boxes. Per-part pitch (rotation about the X axis through the pivot) is supplied at draw time.</summary>
public sealed class CuboidModel
{
    /// <summary>Maximum number of parts in a model.</summary>
    public const int MaxParts = 64;

    private readonly CuboidPart[] _parts;

    /// <summary>Validates and copies the parts. A parent must precede its child; sizes must be positive.</summary>
    public CuboidModel(CuboidPart[] parts)
    {
        ArgumentNullException.ThrowIfNull(parts);
        if (parts.Length == 0 || parts.Length > MaxParts)
        {
            throw new ArgumentException("A model needs 1 to " + MaxParts + " parts.", nameof(parts));
        }

        for (int i = 0; i < parts.Length; i++)
        {
            CuboidPart p = parts[i];
            if (!(p.SizeX > 0f && p.SizeY > 0f && p.SizeZ > 0f))
            {
                throw new ArgumentException("Part " + i + " must have positive sizes.", nameof(parts));
            }
            if (p.Parent < -1 || p.Parent >= i)
            {
                throw new ArgumentException("Part " + i + " has an invalid parent index (must be -1 or less than its own index).", nameof(parts));
            }
        }

        _parts = (CuboidPart[])parts.Clone();
    }

    /// <summary>Number of parts.</summary>
    public int PartCount => _parts.Length;

    /// <summary>The validated parts.</summary>
    internal ReadOnlySpan<CuboidPart> Parts => _parts;
}
