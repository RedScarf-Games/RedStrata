using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using RedStrata.Assets.Images;
using RedStrata.Core.Mathematics;

namespace Terraces.AssetGen;

/// <summary>Triangles with one material. Colours are in the vertices.</summary>
internal sealed class Part(string name, bool textured, bool cutout, bool doubleSided)
{
    public string Name => name;
    public bool Textured => textured;
    public bool Cutout => cutout;
    public bool DoubleSided => doubleSided;
    public List<float> Positions { get; } = [];
    public List<byte> Colors { get; } = [];
    public List<float> Uvs { get; } = [];

    /// <summary>One flat polygon. Its corners may go round either way: the front is the side that <paramref name="outward"/> points to.</summary>
    public void Face(int color, Double3 outward, ReadOnlySpan<Double3> corners, ReadOnlySpan<(double U, double V)> uvs = default)
    {
        bool flip = Double3.Dot(Double3.Cross(corners[1] - corners[0], corners[2] - corners[0]), outward) < 0;
        for (int i = 1; i + 1 < corners.Length; i++)
        {
            foreach (int corner in (ReadOnlySpan<int>)(flip ? [0, i + 1, i] : [0, i, i + 1]))
            {
                Double3 p = corners[corner];
                Positions.AddRange([(float)p.X, (float)p.Y, (float)p.Z]);
                Colors.AddRange([(byte)(color >> 16), (byte)(color >> 8), (byte)color, 255]);
                if (textured) Uvs.AddRange([(float)uvs[corner].U, (float)uvs[corner].V]);
            }
        }
    }

    /// <summary>A solid with four corners above and four below, in the same order round.</summary>
    public void Block(int color, ReadOnlySpan<Double3> top, ReadOnlySpan<Double3> bottom)
    {
        Double3 middle = default;
        for (int i = 0; i < 4; i++) middle += (top[i] + bottom[i]) * 0.125;
        Face(color, top[0] + top[2] - (middle * 2), top);
        Face(color, bottom[0] + bottom[2] - (middle * 2), bottom);
        for (int i = 0; i < 4; i++)
        {
            int next = (i + 1) % 4;
            Face(color, top[i] + bottom[next] - (middle * 2), [top[i], top[next], bottom[next], bottom[i]]);
        }
    }

    public void Box(int color, double x0, double y0, double z0, double x1, double y1, double z1) => Block(color,
        [new(x0, y1, z0), new(x1, y1, z0), new(x1, y1, z1), new(x0, y1, z1)],
        [new(x0, y0, z0), new(x1, y0, z0), new(x1, y0, z1), new(x0, y0, z1)]);
}

/// <summary>A model that is written as a .glb file: positions, colours, one uv set and one embedded texture.</summary>
internal sealed class GlbModel(byte[]? texture = null, int textureSize = 0)
{
    private const int Float = 5126, Byte = 5121;
    private readonly List<Part> _parts = [];
    private readonly List<(string Name, Double3 Middle, Double3 Size)> _solids = [];

    public int TriangleCount
    {
        get
        {
            int count = 0;
            foreach (Part part in _parts) count += part.Positions.Count / 9;
            return count;
        }
    }

    public Part Add(string name, bool textured = false, bool cutout = false, bool doubleSided = false)
    {
        var part = new Part(name, textured, cutout, doubleSided);
        _parts.Add(part);
        return part;
    }

    /// <summary>A box that bodies collide with. It is not drawn: the engine reads it from a node with a name that starts with "solid:".</summary>
    public void Solid(string name, double x0, double y0, double z0, double x1, double y1, double z1) =>
        _solids.Add(("solid:" + name, new Double3(x0 + x1, y0 + y1, z0 + z1) * 0.5, new Double3(x1 - x0, y1 - y0, z1 - z0)));

    public byte[] ToBytes()
    {
        var binary = new MemoryStream();
        var views = new List<(long Offset, long Length)>();
        var accessors = new List<(int Type, string Shape, int Count)>();
        foreach (Part part in _parts)
        {
            int count = part.Positions.Count / 3;
            Append(MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(part.Positions)));
            accessors.Add((Float, "VEC3", count));
            Append(CollectionsMarshal.AsSpan(part.Colors));
            accessors.Add((Byte, "VEC4", count));
            if (!part.Textured) continue;
            Append(MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(part.Uvs)));
            accessors.Add((Float, "VEC2", count));
        }

        if (_solids.Count != 0)
        {
            // One cube of 1 m for all of them. Each node moves and stretches it.
            var cube = new Part("cube", textured: false, cutout: false, doubleSided: false);
            cube.Box(0, -0.5, -0.5, -0.5, 0.5, 0.5, 0.5);
            Append(MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(cube.Positions)));
            accessors.Add((Float, "VEC3", cube.Positions.Count / 3));
        }

        if (texture is not null)
        {
            var png = new MemoryStream();
            Png.Write(png, textureSize, textureSize, texture);
            Append(png.ToArray());
        }

        return Container(Json(views, accessors, binary.Length), binary.ToArray());

        void Append(ReadOnlySpan<byte> data)
        {
            while (binary.Length % 4 != 0) binary.WriteByte(0);
            views.Add((binary.Length, data.Length));
            binary.Write(data);
        }
    }

    private byte[] Json(List<(long Offset, long Length)> views, List<(int Type, string Shape, int Count)> accessors, long bytes)
    {
        var stream = new MemoryStream();
        using (var json = new Utf8JsonWriter(stream))
        {
            json.WriteStartObject();
            json.WriteStartObject("asset");
            json.WriteString("version", "2.0");
            json.WriteString("generator", "terraces-assetgen");
            json.WriteEndObject();
            json.WriteNumber("scene", 0);
            List("scenes", 1, _ =>
            {
                json.WriteStartArray("nodes");
                for (int i = 0; i <= _solids.Count; i++) json.WriteNumberValue(i);
                json.WriteEndArray();
            });
            List("nodes", 1 + _solids.Count, i =>
            {
                json.WriteNumber("mesh", i == 0 ? 0 : 1);
                if (i == 0) return;
                (string name, Double3 middle, Double3 size) = _solids[i - 1];
                json.WriteString("name", name);
                Vector("translation", middle);
                Vector("scale", size);
            });
            List("buffers", 1, _ => json.WriteNumber("byteLength", bytes));
            List("bufferViews", views.Count, i =>
            {
                json.WriteNumber("buffer", 0);
                json.WriteNumber("byteOffset", views[i].Offset);
                json.WriteNumber("byteLength", views[i].Length);
            });
            List("accessors", accessors.Count, i =>
            {
                json.WriteNumber("bufferView", i);
                json.WriteNumber("componentType", accessors[i].Type);
                if (accessors[i].Type == Byte) json.WriteBoolean("normalized", true);
                json.WriteString("type", accessors[i].Shape);
                json.WriteNumber("count", accessors[i].Count);
            });
            List("materials", _parts.Count, i =>
            {
                Part part = _parts[i];
                json.WriteString("name", part.Name);
                if (part.Cutout) json.WriteString("alphaMode", "MASK");
                if (part.DoubleSided) json.WriteBoolean("doubleSided", true);
                if (!part.Textured) return;
                json.WriteStartObject("pbrMetallicRoughness");
                json.WriteStartObject("baseColorTexture");
                json.WriteNumber("index", 0);
                json.WriteEndObject();
                json.WriteEndObject();
            });
            if (texture is not null)
            {
                List("images", 1, _ =>
                {
                    json.WriteString("mimeType", "image/png");
                    json.WriteNumber("bufferView", views.Count - 1);
                });
                List("textures", 1, _ => json.WriteNumber("source", 0));
            }

            int next = 0;
            json.WriteStartArray("meshes");
            json.WriteStartObject();
            List("primitives", _parts.Count, i =>
            {
                json.WriteStartObject("attributes");
                json.WriteNumber("POSITION", next++);
                json.WriteNumber("COLOR_0", next++);
                if (_parts[i].Textured) json.WriteNumber("TEXCOORD_0", next++);
                json.WriteEndObject();
                json.WriteNumber("material", i);
            });
            json.WriteEndObject();
            if (_solids.Count != 0)
            {
                json.WriteStartObject();
                List("primitives", 1, _ =>
                {
                    json.WriteStartObject("attributes");
                    json.WriteNumber("POSITION", next);
                    json.WriteEndObject();
                });
                json.WriteEndObject();
            }

            json.WriteEndArray();
            json.WriteEndObject();

            void Vector(string name, Double3 value)
            {
                json.WriteStartArray(name);
                json.WriteNumberValue(value.X);
                json.WriteNumberValue(value.Y);
                json.WriteNumberValue(value.Z);
                json.WriteEndArray();
            }

            void List(string name, int count, Action<int> item)
            {
                json.WriteStartArray(name);
                for (int i = 0; i < count; i++)
                {
                    json.WriteStartObject();
                    item(i);
                    json.WriteEndObject();
                }

                json.WriteEndArray();
            }
        }

        return stream.ToArray();
    }

    private static byte[] Container(byte[] json, byte[] binary)
    {
        var file = new MemoryStream();
        Word(0x46546C67); // "glTF"
        Word(2);
        Word(0); // The length, known at the end.
        Chunk(0x4E4F534A, json, (byte)' ');
        Chunk(0x004E4942, binary, 0);
        byte[] bytes = file.ToArray();
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(8), bytes.Length);
        return bytes;

        void Chunk(int type, byte[] data, byte padding)
        {
            Word((data.Length + 3) & ~3);
            Word(type);
            file.Write(data);
            while (file.Length % 4 != 0) file.WriteByte(padding);
        }

        void Word(int value)
        {
            Span<byte> word = stackalloc byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(word, value);
            file.Write(word);
        }
    }
}
