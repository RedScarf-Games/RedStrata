using RedStrata.Core.Mathematics;

namespace RedStrata.Render.GL;

/// <summary>Identifies a voxel section by chunk column (Cx, Cz) and vertical section index (Sy).</summary>
public readonly record struct VoxelSectionKey(int Cx, int Sy, int Cz)
{
    /// <summary>Edge length of a section in blocks.</summary>
    public const int Size = 16;

    /// <summary>World-space minimum corner of the section.</summary>
    public Double3 Origin => new(Cx * (double)Size, Sy * (double)Size, Cz * (double)Size);

    /// <summary>Computes the section's minimum corner relative to the eye, as single-precision values for the GPU.</summary>
    public void Offset(Double3 eye, out float x, out float y, out float z)
    {
        Double3 o = Origin;
        x = (float)(o.X - eye.X);
        y = (float)(o.Y - eye.Y);
        z = (float)(o.Z - eye.Z);
    }
}
