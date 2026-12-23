using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using RedStrata.Assets.Pipeline.Cooking;
using RedStrata.Assets.Pipeline.Processors;

namespace RedStrata.Assets.Tests;

/// <summary>Builds small glTF binary files. The JSON can be changed freely before <see cref="Build()"/>.</summary>
internal sealed class GlbBuilder
{
    private readonly MemoryStream _binary = new();

    public JsonObject Root { get; } = new() { ["asset"] = new JsonObject { ["version"] = "2.0" } };

    public JsonArray List(string name)
    {
        if (Root[name] is not JsonArray list) Root[name] = list = new JsonArray();
        return list;
    }

    public int Add(string list, JsonObject item)
    {
        JsonArray target = List(list);
        target.Add((JsonNode)item);
        return target.Count - 1;
    }

    public int View(byte[] data, int stride = 0)
    {
        while (_binary.Length % 4 != 0) _binary.WriteByte(0);
        var view = new JsonObject { ["buffer"] = 0, ["byteOffset"] = _binary.Length, ["byteLength"] = data.Length };
        if (stride != 0) view["byteStride"] = stride;
        _binary.Write(data);
        return Add("bufferViews", view);
    }

    public int Accessor(int view, int componentType, string type, int count, bool normalized = false, int offset = 0)
    {
        var accessor = new JsonObject { ["bufferView"] = view, ["componentType"] = componentType, ["type"] = type, ["count"] = count };
        if (normalized) accessor["normalized"] = true;
        if (offset != 0) accessor["byteOffset"] = offset;
        return Add("accessors", accessor);
    }

    public int Floats(string type, params float[] values) =>
        Accessor(View(MemoryMarshal.AsBytes(values.AsSpan()).ToArray()), 5126, type, values.Length / Width(type));

    public int Bytes(string type, params byte[] values) =>
        Accessor(View(values), 5121, type, values.Length / Width(type), normalized: type != "SCALAR");

    public int UShorts(string type, params ushort[] values) =>
        Accessor(View(MemoryMarshal.AsBytes(values.AsSpan()).ToArray()), 5123, type, values.Length / Width(type), normalized: type != "SCALAR");

    public int UInts(params uint[] values) =>
        Accessor(View(MemoryMarshal.AsBytes(values.AsSpan()).ToArray()), 5125, "SCALAR", values.Length);

    private static int Width(string type) => type == "SCALAR" ? 1 : type[3] - '0';

    public static JsonObject Primitive(int position, int? normal = null, int? uv = null, int? color = null, int? indices = null, int? material = null)
    {
        var attributes = new JsonObject { ["POSITION"] = position };
        if (normal is int n) attributes["NORMAL"] = n;
        if (uv is int t) attributes["TEXCOORD_0"] = t;
        if (color is int c) attributes["COLOR_0"] = c;
        var primitive = new JsonObject { ["attributes"] = attributes };
        if (indices is int i) primitive["indices"] = i;
        if (material is int m) primitive["material"] = m;
        return primitive;
    }

    public int Mesh(params JsonObject[] primitives) =>
        Add("meshes", new JsonObject { ["primitives"] = new JsonArray(primitives.Cast<JsonNode?>().ToArray()) });

    public int Node(int? mesh = null, double[]? translation = null, double[]? rotation = null, double[]? scale = null,
        double[]? matrix = null, int[]? children = null)
    {
        var node = new JsonObject();
        if (mesh is int m) node["mesh"] = m;
        if (translation is not null) node["translation"] = Numbers(translation);
        if (rotation is not null) node["rotation"] = Numbers(rotation);
        if (scale is not null) node["scale"] = Numbers(scale);
        if (matrix is not null) node["matrix"] = Numbers(matrix);
        if (children is not null) node["children"] = new JsonArray(children.Select(c => (JsonNode?)JsonValue.Create(c)).ToArray());
        return Add("nodes", node);
    }

    public static JsonArray Numbers(params double[] values) => new(values.Select(v => (JsonNode?)JsonValue.Create(v)).ToArray());

    public byte[] Build()
    {
        if (_binary.Length > 0 && Root["buffers"] is null)
            Add("buffers", new JsonObject { ["byteLength"] = _binary.Length });
        return Container(Root.ToJsonString(), _binary.ToArray());
    }

    public static byte[] Container(string json, byte[] binary)
    {
        var chunks = new List<byte>();
        AddChunk(chunks, 0x4E4F534A, Encoding.UTF8.GetBytes(json), (byte)' ');
        if (binary.Length > 0) AddChunk(chunks, 0x004E4942, binary, 0);

        var header = new byte[12];
        BinaryPrimitives.WriteUInt32LittleEndian(header, 0x46546C67);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(4), 2);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(8), (uint)(12 + chunks.Count));
        return [.. header, .. chunks];
    }

    private static void AddChunk(List<byte> target, uint type, byte[] data, byte padding)
    {
        int padded = (data.Length + 3) & ~3;
        var header = new byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(header, (uint)padded);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(4), type);
        target.AddRange(header);
        target.AddRange(data);
        for (int i = data.Length; i < padded; i++) target.Add(padding);
    }

    public const string Path = "models/test.glb";

    public static byte[] Cook(byte[] glb) =>
        new GlbProcessor().Process(new ProcessContext("source", Path, glb, PlatformProfile.Desktop));

    public byte[] CookBytes() => Cook(Build());

    public MeshAsset Load() => new MeshLoader().Parse(CookBytes(), null!);

    /// <summary>One counter-clockwise triangle in the XY plane, facing +Z, placed by one node.</summary>
    public static GlbBuilder Triangle(double[]? translation = null, double[]? rotation = null, double[]? scale = null)
    {
        var glb = new GlbBuilder();
        int position = glb.Floats("VEC3", 0, 0, 0, 1, 0, 0, 0, 1, 0);
        int normal = glb.Floats("VEC3", 0, 0, 1, 0, 0, 1, 0, 0, 1);
        glb.Mesh(Primitive(position, normal, indices: glb.UShorts("SCALAR", 0, 1, 2)));
        glb.Node(0, translation, rotation, scale);
        return glb;
    }
}
