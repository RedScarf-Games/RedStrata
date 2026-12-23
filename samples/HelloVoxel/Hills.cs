using RedStrata.Core.Determinism;
using RedStrata.Gameplay;
using RedStrata.World;

// Bump the version whenever the output changes: a save remembers which generator made it.
internal sealed class Hills(BlockSet blocks) : HeightGenerator("hello:hills", 1)
{
    // Registration order is the block's id in saved worlds: append new blocks at the end.
    private readonly MaterialId _grass = blocks.Add("hello:grass", 0x5CA840);
    private readonly MaterialId _dirt = blocks.Add("hello:dirt", 0x855E3D);
    private readonly MaterialId _stone = blocks.Add("hello:stone", 0x8C8C91);

    protected override int HeightAt(ulong seed, int x, int z) =>
        16 + (int)(Noise.Fbm2(seed, x / 48.0, z / 48.0, octaves: 3) * 14);

    protected override MaterialId BlockAt(ulong seed, int x, int y, int z, int depth) =>
        depth == 0 ? _grass : depth < 4 ? _dirt : _stone;
}
