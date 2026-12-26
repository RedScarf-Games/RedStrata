using System;
using RedStrata.Core.Mathematics;
using RedStrata.Core.Serialization;

namespace RedStrata.Storage;

/// <summary>Schema version of one section id.</summary>
public readonly record struct SchemaEntry(ushort Id, ushort Version);

/// <summary>Global section name with the content hash and envelope size of its file.</summary>
public readonly record struct GlobalEntry(string Name, ulong Hash, long Size);

/// <summary>Region position with the content hash and envelope size of its file.</summary>
public readonly record struct RegionEntry(RegionPos Pos, ulong Hash, long Size);

/// <summary>Decoded manifest ("RSWM"). Collections are in canonical order after decoding.</summary>
public sealed record WorldManifest(
    Guid WorldId,
    long Revision,
    byte[] Header,
    SchemaEntry[] Schemas,
    GlobalEntry[] Globals,
    RegionEntry[] Regions)
{
    /// <summary>Format number of the whole world, see <see cref="WorldDirectory.BaseFormat"/>.</summary>
    public ushort Format { get; init; } = WorldDirectory.BaseFormat;
}

/// <summary>Binary codec for <see cref="WorldManifest"/>. Decoding is strict; an intact manifest of a later version throws <see cref="StorageVersionException"/>.</summary>
internal static class ManifestCodec
{
    public const int MaxHeaderBytes = 1 << 20;
    public const int MaxSchemas = 1 << 16;
    public const int MaxGlobals = 1 << 20;
    public const int MaxRegions = 1 << 20;
    public const int MaxNameLength = 64;
    private const string NewerText = "The world was saved by a newer version.";

    public static bool IsValidGlobalName(string name)
    {
        if (name.Length < 1 || name.Length > MaxNameLength)
        {
            return false;
        }

        foreach (char c in name)
        {
            bool ok = (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '_';
            if (!ok)
            {
                return false;
            }
        }

        return true;
    }

    public static byte[] Encode(WorldManifest m)
    {
        SchemaEntry[] schemas = SortedUnique(m.Schemas, (a, b) => a.Id.CompareTo(b.Id));
        GlobalEntry[] globals = SortedUnique(m.Globals, (a, b) => string.CompareOrdinal(a.Name, b.Name));
        RegionEntry[] regions = SortedUnique(m.Regions, (a, b) => a.Pos.X != b.Pos.X ? a.Pos.X.CompareTo(b.Pos.X) : a.Pos.Z.CompareTo(b.Pos.Z));
        if (m.Header.Length > MaxHeaderBytes || m.Revision < 0)
        {
            throw new ArgumentException("Manifest header or revision out of range.");
        }

        using var w = new ByteWriter(256);
        w.WriteU16(m.Format);
        w.WriteBytes(m.WorldId.ToByteArray());
        w.WriteU64((ulong)m.Revision);
        w.WriteBlob(m.Header);
        w.WriteVarU32((uint)schemas.Length);
        foreach (SchemaEntry s in schemas)
        {
            w.WriteU16(s.Id);
            w.WriteU16(s.Version);
        }

        w.WriteVarU32((uint)globals.Length);
        foreach (GlobalEntry g in globals)
        {
            w.WriteString(g.Name);
            w.WriteU64(g.Hash);
            w.WriteVarU64((ulong)g.Size);
        }

        w.WriteVarU32((uint)regions.Length);
        foreach (RegionEntry r in regions)
        {
            w.WriteI32(r.Pos.X);
            w.WriteI32(r.Pos.Z);
            w.WriteU64(r.Hash);
            w.WriteVarU64((ulong)r.Size);
        }

        return Envelope.Wrap("RSWM"u8, w.WrittenSpan);
    }

    public static WorldManifest Decode(ReadOnlySpan<byte> file)
    {
        try
        {
            if (Envelope.IsNewer("RSWM"u8, file)) throw new StorageVersionException(NewerText);
            byte[] payload = Envelope.Unwrap("RSWM"u8, file);
            var r = new ByteReader(payload);
            ushort format = r.ReadU16();
            if (format > WorldDirectory.CurrentFormat) throw new StorageVersionException(NewerText);
            if (format == 0)
            {
                throw new StorageCorruptException("Unsupported manifest format version.");
            }

            var worldId = new Guid(r.ReadBytes(16));
            ulong revision = r.ReadU64();
            if (revision > long.MaxValue)
            {
                throw new StorageCorruptException("Manifest revision out of range.");
            }

            byte[] header = r.ReadBlob(MaxHeaderBytes).ToArray();

            var schemas = new SchemaEntry[r.ReadCount(MaxSchemas)];
            for (int i = 0; i < schemas.Length; i++)
            {
                ushort id = r.ReadU16();
                ushort version = r.ReadU16();
                if (i > 0 && id <= schemas[i - 1].Id)
                {
                    throw new StorageCorruptException("Schema table is not strictly sorted.");
                }

                schemas[i] = new SchemaEntry(id, version);
            }

            var globals = new GlobalEntry[r.ReadCount(MaxGlobals)];
            for (int i = 0; i < globals.Length; i++)
            {
                string name = r.ReadString(MaxNameLength * 4);
                if (!IsValidGlobalName(name))
                {
                    throw new StorageCorruptException("Invalid global section name.");
                }

                if (i > 0 && string.CompareOrdinal(name, globals[i - 1].Name) <= 0)
                {
                    throw new StorageCorruptException("Global table is not strictly sorted.");
                }

                ulong hash = r.ReadU64();
                ulong size = r.ReadVarU64();
                if (size == 0 || size > int.MaxValue)
                {
                    throw new StorageCorruptException("Global size out of range.");
                }

                globals[i] = new GlobalEntry(name, hash, (long)size);
            }

            var regions = new RegionEntry[r.ReadCount(MaxRegions)];
            for (int i = 0; i < regions.Length; i++)
            {
                int x = r.ReadI32();
                int z = r.ReadI32();
                ulong hash = r.ReadU64();
                ulong size = r.ReadVarU64();
                if (size == 0 || size > int.MaxValue)
                {
                    throw new StorageCorruptException("Region size out of range.");
                }

                if (i > 0)
                {
                    RegionPos prev = regions[i - 1].Pos;
                    if (prev.X > x || (prev.X == x && prev.Z >= z))
                    {
                        throw new StorageCorruptException("Region table is not strictly sorted.");
                    }
                }

                regions[i] = new RegionEntry(new RegionPos(x, z), hash, (long)size);
            }

            r.ExpectEnd();
            return new WorldManifest(worldId, (long)revision, header, schemas, globals, regions) { Format = format };
        }
        catch (WireFormatException e)
        {
            throw new StorageCorruptException("Manifest is malformed.", e);
        }
    }

    private static T[] SortedUnique<T>(T[] source, Comparison<T> comparison)
    {
        T[] copy = (T[])source.Clone();
        Array.Sort(copy, comparison);
        for (int i = 1; i < copy.Length; i++)
        {
            if (comparison(copy[i - 1], copy[i]) == 0)
            {
                throw new ArgumentException("Duplicate manifest entry.");
            }
        }

        return copy;
    }
}
