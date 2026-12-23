using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using RedStrata.Assets.Pipeline.Cooking;

namespace RedStrata.Assets.Pipeline.Processors;

/// <summary>
/// Cooks a small subset of FTL-style string tables (.ftl) into the STR layout.
/// Syntax: <c>key = value</c> per line; lines starting with <c>#</c> at column 0 are comments;
/// blank lines are ignored; indented lines continue the previous value (joined with '\n').
/// Braces in values must balance. Keys must be unique, non-empty and contain no whitespace.
/// Output entries are sorted by key UTF-8 bytes.
/// </summary>
public sealed class FtlProcessor : IAssetProcessor
{
    private const int MaxEntries = 1 << 20;
    private const int MaxKeyBytes = 1024;
    private const int MaxValueBytes = 1 << 20;

    private static readonly string[] s_extensions = { ".ftl" };

    /// <inheritdoc />
    public string Id => "ftl-string-table";

    /// <inheritdoc />
    public int Version => 1;

    /// <inheritdoc />
    public string Settings => string.Empty;

    /// <inheritdoc />
    public IReadOnlyList<string> Extensions => s_extensions;

    /// <inheritdoc />
    public uint FourCC => AssetTypes.StringTable;

    private sealed class Entry
    {
        public Entry(string key, string value, int line)
        {
            Key = key;
            Value = value;
            Line = line;
        }

        public string Key { get; }
        public string Value { get; set; }
        public int Line { get; }
        public int Depth { get; set; }
    }

    /// <inheritdoc />
    public byte[] Process(ProcessContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        string text = ProcessorSupport.DecodeUtf8(context, context.Source);
        if (text.Length > 0 && text[0] == '﻿')
        {
            text = text.Substring(1);
        }

        var entries = new List<Entry>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        Entry? current = null;

        string[] lines = text.Split('\n');
        for (int n = 0; n < lines.Length; n++)
        {
            int lineNo = n + 1;
            string line = lines[n].TrimEnd('\r');
            string trimmed = line.Trim(' ', '\t');
            if (trimmed.Length == 0)
            {
                continue;
            }

            if (line[0] == '#')
            {
                continue;
            }

            if ((line[0] == ' ' || line[0] == '\t') && current is not null)
            {
                string piece = current.Depth > 0 ? line : trimmed;
                current.Value = current.Value + "\n" + piece;
                current.Depth += BraceDelta(piece);
                if (current.Depth < 0)
                {
                    throw Bad(context, lineNo, "unbalanced '}'");
                }

                continue;
            }

            int eq = line.IndexOf('=');
            if (eq < 0)
            {
                throw Bad(context, lineNo, "expected 'key = value'");
            }

            string key = line.Substring(0, eq).Trim(' ', '\t');
            if (key.Length == 0)
            {
                throw Bad(context, lineNo, "empty key");
            }

            foreach (char c in key)
            {
                if (c == ' ' || c == '\t')
                {
                    throw Bad(context, lineNo, "key contains whitespace");
                }
            }

            if (Encoding.UTF8.GetByteCount(key) > MaxKeyBytes)
            {
                throw Bad(context, lineNo, "key too long");
            }

            if (!seen.Add(key))
            {
                throw Bad(context, lineNo, $"duplicate key '{key}'");
            }

            if (entries.Count >= MaxEntries)
            {
                throw Bad(context, lineNo, "too many entries");
            }

            string value = line.Substring(eq + 1).Trim(' ', '\t');
            current = new Entry(key, value, lineNo)
            {
                Depth = BraceDelta(value),
            };
            if (current.Depth < 0)
            {
                throw Bad(context, lineNo, "unbalanced '}'");
            }

            entries.Add(current);
        }

        foreach (Entry e in entries)
        {
            if (e.Depth != 0)
            {
                throw Bad(context, e.Line, $"unbalanced braces in value of '{e.Key}'");
            }
        }

        var encoded = new List<(byte[] Key, byte[] Value)>(entries.Count);
        foreach (Entry e in entries)
        {
            byte[] keyBytes = Encoding.UTF8.GetBytes(e.Key);
            byte[] valueBytes = Encoding.UTF8.GetBytes(e.Value);
            if (valueBytes.Length > MaxValueBytes)
            {
                throw Bad(context, e.Line, "value too long");
            }

            encoded.Add((keyBytes, valueBytes));
        }

        encoded.Sort((a, b) => a.Key.AsSpan().SequenceCompareTo(b.Key));
        return WriteStr(encoded);
    }

    private static byte[] WriteStr(List<(byte[] Key, byte[] Value)> encoded)
    {
        long total = 4;
        foreach (var (k, v) in encoded)
        {
            total += 8 + k.Length + v.Length;
        }

        if (total > int.MaxValue)
        {
            throw new InvalidDataException("string table too large");
        }

        var buffer = new byte[total];
        int pos = 0;
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(pos), (uint)encoded.Count);
        pos += 4;
        foreach (var (k, v) in encoded)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(pos), (uint)k.Length);
            pos += 4;
            k.CopyTo(buffer, pos);
            pos += k.Length;
            BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(pos), (uint)v.Length);
            pos += 4;
            v.CopyTo(buffer, pos);
            pos += v.Length;
        }

        return buffer;
    }

    private static int BraceDelta(string s)
    {
        int d = 0;
        foreach (char c in s)
        {
            if (c == '{')
            {
                d++;
            }
            else if (c == '}')
            {
                d--;
            }
        }

        return d;
    }

    private static AssetProcessException Bad(ProcessContext ctx, int line, string message)
    {
        return ProcessorSupport.Fail(ctx, $"line {line}: {message}");
    }
}
