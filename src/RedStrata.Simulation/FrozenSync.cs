using System;
using RedStrata.Core.Mathematics;
using RedStrata.Entities;
using RedStrata.World.Regions;

namespace RedStrata.Simulation;

/// <summary>Adds and removes the <see cref="Frozen"/> tag on <see cref="RegionMember"/> entities
/// according to region activity. Changes are recorded in a <see cref="CommandBuffer"/> and applied
/// by the caller at a playback point.</summary>
public static class FrozenSync
{
    /// <summary>Queues tag changes for members of woken and frozen regions.</summary>
    /// <param name="world">Entity world to inspect (read only).</param>
    /// <param name="commands">Command buffer receiving the tag changes.</param>
    /// <param name="woken">Regions that became active; their members are unfrozen.</param>
    /// <param name="frozen">Regions that went inactive; their members are frozen.</param>
    public static void Apply(EntityWorld world, CommandBuffer commands, ReadOnlySpan<RegionWake> woken, ReadOnlySpan<RegionPos> frozen)
    {
        if (woken.IsEmpty && frozen.IsEmpty)
        {
            return;
        }
        QueryView query = world.Query().With<RegionMember>().IncludeFrozen().Build();
        foreach (ChunkView chunk in query.Chunks())
        {
            ReadOnlySpan<Entity> entities = chunk.Entities;
            ReadOnlySpan<RegionMember> members = chunk.Read<RegionMember>();
            for (int i = 0; i < entities.Length; i++)
            {
                RegionPos pos = members[i].Pos;
                bool isFrozen = world.Has<Frozen>(entities[i]);
                if (ContainsWake(woken, pos))
                {
                    if (isFrozen)
                    {
                        commands.Remove<Frozen>(entities[i]);
                    }
                }
                else if (!isFrozen && ContainsPos(frozen, pos))
                {
                    commands.Add(entities[i], default(Frozen));
                }
            }
        }
    }

    private static bool ContainsWake(ReadOnlySpan<RegionWake> woken, RegionPos pos)
    {
        for (int i = 0; i < woken.Length; i++)
        {
            if (woken[i].Pos.Equals(pos))
            {
                return true;
            }
        }
        return false;
    }

    private static bool ContainsPos(ReadOnlySpan<RegionPos> list, RegionPos pos)
    {
        for (int i = 0; i < list.Length; i++)
        {
            if (list[i].Equals(pos))
            {
                return true;
            }
        }
        return false;
    }
}
