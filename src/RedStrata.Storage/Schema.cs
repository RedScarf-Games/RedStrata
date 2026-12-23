using System;
using System.Collections.Generic;

namespace RedStrata.Storage;

/// <summary>Transforms one section payload from version N to N+1.</summary>
public delegate byte[] SectionMigration(ReadOnlySpan<byte> fromPayload);

/// <summary>Current schema version per section id.</summary>
public sealed class SchemaTable
{
    private readonly Dictionary<ushort, ushort> _versions = new();

    /// <summary>Creates an empty table.</summary>
    public SchemaTable()
    {
    }

    /// <summary>Creates a table from manifest entries.</summary>
    public SchemaTable(IEnumerable<SchemaEntry> entries)
    {
        foreach (SchemaEntry e in entries)
        {
            _versions[e.Id] = e.Version;
        }
    }

    /// <summary>Sets the current version for a section id.</summary>
    public void Set(ushort sectionId, ushort version) => _versions[sectionId] = version;

    /// <summary>Attempts to read the version for a section id.</summary>
    public bool TryGetVersion(ushort sectionId, out ushort version) => _versions.TryGetValue(sectionId, out version);

    /// <summary>Returns entries sorted by section id.</summary>
    public SchemaEntry[] ToEntries()
    {
        var entries = new SchemaEntry[_versions.Count];
        int i = 0;
        foreach (KeyValuePair<ushort, ushort> kv in _versions)
        {
            entries[i++] = new SchemaEntry(kv.Key, kv.Value);
        }

        Array.Sort(entries, (a, b) => a.Id.CompareTo(b.Id));
        return entries;
    }
}

/// <summary>Registry of single-step migrations keyed by (section id, from version).</summary>
public sealed class MigrationRegistry
{
    private readonly Dictionary<(ushort Id, ushort From), SectionMigration> _steps = new();

    /// <summary>Registers the step that upgrades <paramref name="sectionId"/> from <paramref name="fromVersion"/> to fromVersion + 1.</summary>
    public void Register(ushort sectionId, ushort fromVersion, SectionMigration migration)
    {
        ArgumentNullException.ThrowIfNull(migration);
        if (fromVersion == ushort.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(fromVersion));
        }

        if (!_steps.TryAdd((sectionId, fromVersion), migration))
        {
            throw new InvalidOperationException("Migration already registered for section " + sectionId + " from version " + fromVersion + ".");
        }
    }

    /// <summary>Applies steps from the stored version until the current version is reached.</summary>
    public byte[] Upgrade(ushort sectionId, ushort storedVersion, ushort currentVersion, ReadOnlySpan<byte> payload)
    {
        if (storedVersion > currentVersion)
        {
            throw new StorageCorruptException("Section version is newer than the current schema.");
        }

        byte[] data = payload.ToArray();
        for (int v = storedVersion; v < currentVersion; v++)
        {
            if (!_steps.TryGetValue((sectionId, (ushort)v), out SectionMigration? step))
            {
                throw new InvalidOperationException("No migration for section " + sectionId + " from version " + v + ".");
            }

            data = step(data);
        }

        return data;
    }

    /// <summary>Upgrades a parsed section to <paramref name="currentVersion"/>.</summary>
    public byte[] Upgrade(Section section, ushort currentVersion) =>
        Upgrade(section.Id, section.Version, currentVersion, section.Payload);
}
