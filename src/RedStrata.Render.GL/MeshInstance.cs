using RedStrata.Core.Mathematics;

namespace RedStrata.Render.GL;

/// <summary>One placement of a <see cref="StaticMesh"/>. A default value has scale 0 and is not drawn: use the constructor.</summary>
/// <param name="Position">Where the origin of the mesh is, in world metres.</param>
/// <param name="Yaw">Turn about the Y axis in radians: 0 keeps +Z of the mesh, PI/2 turns it to +X, as for the camera.</param>
/// <param name="Scale">Size factor, finite and not negative.</param>
/// <param name="Tint">Colour 0xRRGGBB that multiplies the vertex colours; the highest byte is not used.</param>
/// <param name="Light">Sky light 0 to 15 in the low four bits and block light in the high four, as for land.</param>
public readonly record struct MeshInstance(Double3 Position, double Yaw = 0, double Scale = 1, uint Tint = 0xFFFFFF, byte Light = 0x0F);
