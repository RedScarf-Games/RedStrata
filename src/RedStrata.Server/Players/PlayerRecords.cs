using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using RedStrata.Core.Serialization;
using RedStrata.Entities;
using RedStrata.Entities.Serialization;
using RedStrata.Hosting;

namespace RedStrata.Server.Players;

/// <summary>Whether a stored player record can be applied.</summary>
internal enum PlayerRecordFault
{
    /// <summary>It can.</summary>
    None = 0,
    /// <summary>A newer version of the game wrote it. It is intact, only this server cannot read it.</summary>
    Newer,
    /// <summary>It is malformed, or a component codec refuses its data.</summary>
    Damaged,
}

/// <summary>
/// Encodes and decodes a player's persistent components as a standalone record. Players are stored
/// outside region sections, so a stale copy never reloads with the spawn region. Stateless helpers.
/// </summary>
public static class PlayerRecords
{
    /// <summary>Record format version written as the first byte.</summary>
    public const byte FormatVersion = 1;

    /// <summary>Largest accepted record in bytes.</summary>
    public const int MaxRecordBytes = 64 * 1024;

    private const int MaxComponents = 256;
    private const int MaxNameBytes = 128;

    /// <summary>Encodes every persistent component present on an entity, and the data kept for it.</summary>
    public static byte[] Encode(EntityWorld world, Entity entity, ComponentCodecRegistry codecs, UnknownComponents? unknown = null)
    {
        ReadOnlySpan<UnknownComponent> kept = unknown is null ? default : unknown.Of(entity);
        int count = kept.Length;
        for (int i = 0; i < codecs.Count; i++)
        {
            IComponentCodec c = codecs[i];
            if ((c.Flags & ComponentCodecFlags.Persistent) != 0 && c.Has(world, entity)) count++;
        }

        using var writer = new ByteWriter(256);
        writer.WriteU8(FormatVersion);
        writer.WriteVarU32((uint)count);
        using var body = new ByteWriter(64);
        for (int i = 0; i < codecs.Count; i++)
        {
            IComponentCodec c = codecs[i];
            if ((c.Flags & ComponentCodecFlags.Persistent) == 0 || !c.Has(world, entity)) continue;
            body.Reset();
            c.Write(world, entity, body);
            writer.WriteString(c.Name);
            writer.WriteU16(c.Version);
            writer.WriteBlob(body.WrittenSpan);
        }

        foreach (UnknownComponent c in kept)
        {
            writer.WriteString(c.Name);
            writer.WriteU16(c.Version);
            writer.WriteBlob(c.Data);
        }

        return writer.ToArray();
    }

    /// <summary>
    /// Finds out whether a record can be applied, without a player: its components are read into an entity of a world of
    /// their own, as they are when a region is loaded.
    /// </summary>
    /// <param name="codecs">Frozen codec registry.</param>
    /// <param name="record">Record to check.</param>
    /// <param name="problem">What is wrong, for the log.</param>
    internal static PlayerRecordFault Check(ComponentCodecRegistry codecs, ReadOnlySpan<byte> record, out string? problem)
    {
        problem = null;
        if (record.Length > 0 && record[0] > FormatVersion)
        {
            problem = "its format " + record[0] + " is newer than " + FormatVersion;
            return PlayerRecordFault.Newer;
        }

        if (!TryParse(codecs, record, out List<(IComponentCodec Codec, ushort Version, byte[] Body)>? components, out _))
        {
            problem = "it is malformed";
            return PlayerRecordFault.Damaged;
        }

        foreach ((IComponentCodec codec, ushort version, _) in components)
        {
            if (version <= codec.Version) continue;
            problem = "version " + version + " of its component '" + codec.Name + "' is newer than " + codec.Version;
            return PlayerRecordFault.Newer;
        }

        var world = new EntityWorld();
        Entity entity = world.Create();
        foreach ((IComponentCodec codec, ushort version, byte[] bytes) in components)
        {
            try
            {
                var body = new ByteReader(bytes);
                codec.Read(world, entity, ref body, version);
            }
            catch (Exception ex)
            {
                problem = "its component '" + codec.Name + "' cannot be read: " + ex.Message;
                return PlayerRecordFault.Damaged;
            }
        }

        return PlayerRecordFault.None;
    }

    /// <summary>
    /// Applies a record to an entity. Returns false (and changes nothing) when the record is malformed or has a component of a
    /// newer version. Components without a codec go to <paramref name="unknown"/>, or are skipped without it. A codec that throws
    /// leaves the entity half written: destroy it.
    /// </summary>
    public static bool TryApply(EntityWorld world, Entity entity, ComponentCodecRegistry codecs, ReadOnlySpan<byte> record,
        UnknownComponents? unknown = null)
    {
        if (!TryParse(codecs, record, out List<(IComponentCodec Codec, ushort Version, byte[] Body)>? components, out List<UnknownComponent> others)) return false;
        foreach (var item in components)
        {
            if (item.Version > item.Codec.Version) return false;
        }

        foreach (var item in components)
        {
            var body = new ByteReader(item.Body);
            item.Codec.Read(world, entity, ref body, item.Version);
        }

        if (unknown is not null)
        {
            foreach (UnknownComponent other in others) unknown.Keep(entity, other);
        }

        return true;
    }

    private static bool TryParse(ComponentCodecRegistry codecs, ReadOnlySpan<byte> record,
        [NotNullWhen(true)] out List<(IComponentCodec Codec, ushort Version, byte[] Body)>? components, out List<UnknownComponent> others)
    {
        components = null;
        others = new List<UnknownComponent>();
        if (record.Length > MaxRecordBytes) return false;

        var pending = new List<(IComponentCodec Codec, ushort Version, byte[] Body)>();
        try
        {
            var reader = new ByteReader(record);
            if (reader.ReadU8() != FormatVersion) return false;
            uint count = reader.ReadVarU32();
            if (count > MaxComponents) return false;
            for (uint n = 0; n < count; n++)
            {
                string name = reader.ReadString(MaxNameBytes);
                ushort version = reader.ReadU16();
                ReadOnlySpan<byte> blob = reader.ReadBlob(MaxRecordBytes);
                if (codecs.TryGetId(name, out int id) && (codecs[id].Flags & ComponentCodecFlags.Persistent) != 0)
                {
                    pending.Add((codecs[id], version, blob.ToArray()));
                }
                else
                {
                    others.Add(new UnknownComponent(name, version, blob.ToArray()));
                }
            }
        }
        catch (WireFormatException)
        {
            return false;
        }

        components = pending;
        return true;
    }
}
