using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using RedStrata.Core.Serialization;

namespace RedStrata.Storage;

/// <summary>One versioned, checksummed section inside a region payload.</summary>
public readonly struct Section(ushort id, ushort version, byte[] payload)
{
    /// <summary>Section id, unique within a region.</summary>
    public ushort Id => id;

    /// <summary>Schema version the payload was written with.</summary>
    public ushort Version => version;

    /// <summary>Section payload bytes.</summary>
    public byte[] Payload => payload;
}

/// <summary>
/// Builds a section container: per section id u16, schema version u16, length u32, CRC32C u32 over payload, payload.
/// Sections are emitted in ascending id order so output is deterministic.
/// </summary>
public sealed class SectionWriter
{
    public const int HeaderSize = 12;
    public const int MaxSections = 4096;
    public const int MaxSectionBytes = 64 * 1024 * 1024;

    private readonly List<Section> _sections = new();

    /// <summary>Adds a section with a copy of the payload.</summary>
    public void Add(ushort id, ushort version, ReadOnlySpan<byte> payload)
    {
        if (payload.Length > MaxSectionBytes)
        {
            throw new ArgumentException("Section payload is too large.", nameof(payload));
        }

        Append(new Section(id, version, payload.ToArray()));
    }

    /// <summary>Copies an existing section unchanged (used when a section is not re-simulated).</summary>
    public void Copy(Section section) => Add(section.Id, section.Version, section.Payload);

    /// <summary>Serialises all sections into one container.</summary>
    public byte[] Build()
    {
        Section[] sorted = _sections.ToArray();
        Array.Sort(sorted, (a, b) => a.Id.CompareTo(b.Id));
        long total = 0;
        for (int i = 0; i < sorted.Length; i++)
        {
            if (i > 0 && sorted[i - 1].Id == sorted[i].Id)
            {
                throw new InvalidOperationException("Duplicate section id " + sorted[i].Id + ".");
            }

            total += HeaderSize + sorted[i].Payload.Length;
        }

        byte[] buffer = new byte[total];
        int offset = 0;
        foreach (Section s in sorted)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(offset), s.Id);
            BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(offset + 2), s.Version);
            BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(offset + 4), (uint)s.Payload.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(offset + 8), Crc32C.Compute(s.Payload));
            s.Payload.CopyTo(buffer, offset + HeaderSize);
            offset += HeaderSize + s.Payload.Length;
        }

        return buffer;
    }

    private void Append(Section section)
    {
        if (_sections.Count >= MaxSections)
        {
            throw new InvalidOperationException("Too many sections in one region.");
        }

        _sections.Add(section);
    }
}

/// <summary>Parses a section container with strict validation.</summary>
public static class SectionReader
{
    /// <summary>Returns the sections in stored order. Throws <see cref="StorageCorruptException"/> on any defect.</summary>
    public static Section[] Parse(ReadOnlySpan<byte> data)
    {
        var list = new List<Section>();
        int offset = 0;
        while (offset < data.Length)
        {
            if (data.Length - offset < SectionWriter.HeaderSize)
            {
                throw new StorageCorruptException("Truncated section header.");
            }

            ushort id = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(offset));
            ushort version = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(offset + 2));
            uint length = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset + 4));
            uint crc = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset + 8));
            offset += SectionWriter.HeaderSize;

            if (length > (long)(data.Length - offset))
            {
                throw new StorageCorruptException("Section length exceeds container.");
            }

            ReadOnlySpan<byte> payload = data.Slice(offset, (int)length);
            if (Crc32C.Compute(payload) != crc)
            {
                throw new StorageCorruptException("Section CRC32C mismatch for id " + id + ".");
            }

            if (list.Count > 0 && id <= list[list.Count - 1].Id)
            {
                throw new StorageCorruptException("Sections are not strictly ascending.");
            }

            if (list.Count >= SectionWriter.MaxSections)
            {
                throw new StorageCorruptException("Too many sections.");
            }

            list.Add(new Section(id, version, payload.ToArray()));
            offset += (int)length;
        }

        return list.ToArray();
    }
}
