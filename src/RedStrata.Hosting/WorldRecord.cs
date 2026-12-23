using System;
using System.Collections.Generic;
using System.Text;
using RedStrata.Core.Serialization;
using RedStrata.Entities.Serialization;
using RedStrata.Storage;
using RedStrata.World;
using RedStrata.World.Serialization;

namespace RedStrata.Hosting;

/// <summary>
/// The "world" data file: what the world was made from and what its numbers mean. It is stored in the same commit as the first
/// regions that need it.
/// </summary>
internal sealed class WorldRecord
{
    public const string FileName = "world";

    private const ushort IdentitySection = 1;
    private const ushort PaletteSection = 2;
    private const ushort CodecSection = 3;
    private const ushort WriterSection = 4;
    private const int MaxNameBytes = 1024;
    private const int MaxCodecs = 1 << 16;
    private const int MaxLayoutY = 1 << 20;

    private readonly SortedDictionary<string, ushort> _codecs = new(StringComparer.Ordinal);
    private string _engine = "";

    private WorldRecord(ulong seed, GeneratorKey generator, int minY, int maxY, int firstMinY, WorldPalette palette)
    {
        Seed = seed;
        Generator = generator;
        MinY = minY;
        MaxY = maxY;
        FirstMinY = firstMinY;
        Palette = palette;
    }

    public ulong Seed { get; }
    public GeneratorKey Generator { get; }
    public int MinY { get; }
    public int MaxY { get; }

    /// <summary>Lowest Y of the world when it was made. Chunks of version 1 do not say where they begin.</summary>
    public int FirstMinY { get; }

    public WorldPalette Palette { get; }

    /// <summary><see cref="HostedWorldOptions.SaveVersion"/> of the last save.</summary>
    public uint SaveVersion { get; private set; }

    /// <summary>The record of a world that is made with these options, or of an older one that has none yet.</summary>
    /// <exception cref="InvalidOperationException">The name of the generator is too long to be stored.</exception>
    public static WorldRecord Create(HostedWorldOptions o)
    {
        GeneratorKey generator = o.Generator.Key;
        if (Encoding.UTF8.GetByteCount(generator.Name) > MaxNameBytes)
        {
            throw new InvalidOperationException("The name of the generator is longer than " + MaxNameBytes + " bytes and cannot be stored.");
        }

        return new(o.Seed, generator, o.Layout.MinY, o.Layout.MaxY, o.Layout.MinY, new WorldPalette());
    }

    /// <summary>Compares what cannot change with the options.</summary>
    /// <exception cref="WorldMismatchException">Something differs.</exception>
    public void RequireSameWorld(HostedWorldOptions o)
    {
        GeneratorKey now = o.Generator.Key;
        string? problem =
            Seed != o.Seed ? "with another seed"
            : Generator != now ? "by the generator " + Text(Generator) + ", but the game asks for " + Text(now)
            : MinY != o.Layout.MinY || MaxY != o.Layout.MaxY
                ? "with the height " + MinY + " to " + MaxY + ", but the game asks for " + o.Layout.MinY + " to " + o.Layout.MaxY
            : null;
        if (problem is not null) throw new WorldMismatchException("The world was made " + problem + ".");

        static string Text(GeneratorKey key) => "\"" + key.Name + "\" version " + key.Version;
    }

    /// <summary>Compares the version of the game and of its saved components.</summary>
    /// <exception cref="StorageVersionException">A newer version of the game saved the world.</exception>
    public void RequireNotNewer(HostedWorldOptions o)
    {
        if (SaveVersion > o.SaveVersion)
        {
            throw new StorageVersionException("The world was saved by a newer version of the game: save version " + SaveVersion
                + ", but this one is " + o.SaveVersion + ".");
        }

        if (o.Codecs is null) return;
        for (int i = 0; i < o.Codecs.Count; i++)
        {
            IComponentCodec codec = o.Codecs[i];
            if (IsSaved(codec) && _codecs.TryGetValue(codec.Name, out ushort stored) && stored > codec.Version)
            {
                throw new StorageVersionException("The world was saved by a newer version of the game: component \"" + codec.Name
                    + "\" has version " + stored + ", but this one has " + codec.Version + ".");
            }
        }
    }

    /// <summary>Takes over the versions of the running game. True when that changes the record.</summary>
    public bool Update(HostedWorldOptions o)
    {
        string engine = typeof(WorldRecord).Assembly.GetName().Version?.ToString() ?? "";
        bool changed = engine != _engine || SaveVersion != o.SaveVersion;
        _engine = engine;
        SaveVersion = o.SaveVersion;
        for (int i = 0; i < (o.Codecs?.Count ?? 0); i++)
        {
            IComponentCodec codec = o.Codecs![i];
            if (!IsSaved(codec) || (_codecs.TryGetValue(codec.Name, out ushort stored) && stored == codec.Version)) continue;
            if (Encoding.UTF8.GetByteCount(codec.Name) > EntityPersistence.MaxCodecNameBytes)
            {
                throw new InvalidOperationException("The name of the component codec \"" + codec.Name + "\" is longer than "
                    + EntityPersistence.MaxCodecNameBytes + " bytes and cannot be stored.");
            }

            _codecs[codec.Name] = codec.Version;
            changed = true;
        }

        return changed;
    }

    public byte[] Encode()
    {
        var sections = new SectionWriter();
        using var w = new ByteWriter();
        w.WriteU64(Seed);
        w.WriteString(Generator.Name);
        w.WriteI32(Generator.Version);
        w.WriteI32(MinY);
        w.WriteI32(MaxY);
        w.WriteI32(FirstMinY);
        sections.Add(IdentitySection, 1, w.WrittenSpan);

        w.Reset();
        Palette.Write(w);
        sections.Add(PaletteSection, 1, w.WrittenSpan);

        w.Reset();
        w.WriteVarU32((uint)_codecs.Count);
        foreach ((string name, ushort version) in _codecs)
        {
            w.WriteString(name);
            w.WriteU16(version);
        }

        sections.Add(CodecSection, 1, w.WrittenSpan);

        w.Reset();
        w.WriteString(_engine);
        w.WriteU32(SaveVersion);
        sections.Add(WriterSection, 1, w.WrittenSpan);
        return sections.Build();
    }

    /// <exception cref="StorageCorruptException">The bytes are malformed.</exception>
    public static WorldRecord Decode(ReadOnlySpan<byte> file)
    {
        Section[] sections = SectionReader.Parse(file);
        if (sections.Length != 4) throw Damaged(null);
        for (int i = 0; i < sections.Length; i++)
        {
            if (sections[i].Id != IdentitySection + i || sections[i].Version != 1) throw Damaged(null);
        }

        try
        {
            var r = new ByteReader(sections[0].Payload);
            ulong seed = r.ReadU64();
            var generator = new GeneratorKey(r.ReadString(MaxNameBytes), r.ReadI32());
            int minY = r.ReadI32();
            int maxY = r.ReadI32();
            int firstMinY = r.ReadI32();
            r.ExpectEnd();
            if (minY < -MaxLayoutY || maxY > MaxLayoutY || minY >= maxY || firstMinY < minY || firstMinY >= maxY) throw Damaged(null);

            r = new ByteReader(sections[1].Payload);
            WorldPalette palette = WorldPalette.Read(ref r);
            r.ExpectEnd();

            var record = new WorldRecord(seed, generator, minY, maxY, firstMinY, palette);
            r = new ByteReader(sections[2].Payload);
            int codecs = r.ReadCount(MaxCodecs);
            for (int i = 0; i < codecs; i++)
            {
                if (!record._codecs.TryAdd(r.ReadString(MaxNameBytes), r.ReadU16())) throw Damaged(null);
            }

            r.ExpectEnd();
            r = new ByteReader(sections[3].Payload);
            record._engine = r.ReadString(MaxNameBytes);
            record.SaveVersion = r.ReadU32();
            r.ExpectEnd();
            return record;
        }
        catch (Exception ex) when (ex is WireFormatException or ArgumentException)
        {
            throw Damaged(ex);
        }
    }

    private static bool IsSaved(IComponentCodec codec) => (codec.Flags & ComponentCodecFlags.Persistent) != 0;

    private static StorageCorruptException Damaged(Exception? cause) =>
        cause is null ? new("The data file \"world\" is damaged.") : new("The data file \"world\" is damaged.", cause);
}
