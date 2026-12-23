using System;

namespace RedStrata.Meshing;

public sealed partial class SectionMesher
{
    // Plane 6: x = z, plane 7: x = 16 - z (cell-local corners: bottom a, bottom b, top b, top a).
    private static readonly int[] CrossAx = { 0, 1, 1, 0 };
    private static readonly int[] CrossY = { 0, 0, 1, 1 };

    private void EmitCrosses(MeshBuffer output)
    {
        for (int z = 0; z < SectionSize; z++)
        {
            for (int y = 0; y < SectionSize; y++)
            {
                for (int x = 0; x < SectionSize; x++)
                {
                    int ci = CacheIndex(x, y, z);
                    VoxelAppearance app = _cache[ci];
                    if (app.Mode != VoxelRenderMode.Cross)
                    {
                        continue;
                    }

                    EmitPlane(output, app, x, y, z, 6, _light[ci], false);
                    EmitPlane(output, app, x, y, z, 6, _light[ci], true);
                    EmitPlane(output, app, x, y, z, 7, _light[ci], false);
                    EmitPlane(output, app, x, y, z, 7, _light[ci], true);
                }
            }
        }
    }

    private static void EmitPlane(MeshBuffer output, VoxelAppearance app, int x, int y, int z, int normal, byte light, bool reverse)
    {
        byte flags = Flags(normal, 3, app);
        for (int i = 0; i < 4; i++)
        {
            int k = reverse ? 3 - i : i;
            int ax = CrossAx[k];
            // Plane 6 runs (0,0)-(1,1) in x/z; plane 7 runs (0,1)-(1,0).
            int px = x + ax;
            int pz = z + (normal == 6 ? ax : 1 - ax);
            output.Add(false, (byte)px, (byte)(y + CrossY[k]), (byte)pz, flags, app.SideLayer, light, app.Tint);
        }
    }
}
