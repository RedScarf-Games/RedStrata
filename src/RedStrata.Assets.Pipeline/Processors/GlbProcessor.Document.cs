using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;
using RedStrata.Assets;
using RedStrata.Assets.Pipeline.Cooking;
using RedStrata.Core.Determinism;

namespace RedStrata.Assets.Pipeline.Processors;

public sealed partial class GlbProcessor
{
    private const int MaxJsonBytes = 16 << 20;
    private const int MaxNodes = 10_000;
    private const int MaxNodeDepth = 64;
    private const int MaxMeshes = 10_000;
    private const int MaxPrimitives = 10_000;
    private const int MaxInstances = 100_000; // Primitives as placed by the nodes.
    private const int MaxAccessors = 100_000;
    private const int MaxMaterials = MeshAsset.MaxSubmeshes - 1; // One submesh is left for primitives without a material.
    private const int MaxImages = 256;
    private const int MaxSamplers = 256;
    private const int WrapRepeat = 10497;

    private const string TextureTransform = "KHR_texture_transform";

    private const int TypeByte = 5121, TypeShort = 5123, TypeInt = 5125, TypeFloat = 5126;

    /// <summary>A validated view of the elements of one accessor inside the binary chunk.</summary>
    private readonly record struct Accessor(int Index, int Offset, int Stride, int Count, int ComponentType, int Components, bool Normalized);

    /// <summary>A buffer view inside the binary chunk; the stride is 0 when the file gives none.</summary>
    private readonly record struct BufferView(int Offset, int Length, int Stride);

    private readonly record struct Primitive(int Position, int Normal, int TexCoord, int Color, int Indices, int Material);

    /// <summary>u' = A u + B v + X and v' = C u + D v + Y.</summary>
    private readonly record struct UvTransform(double A, double B, double C, double D, double X, double Y)
    {
        public static readonly UvTransform Identity = new(1, 0, 0, 1, 0, 0);
    }

    /// <summary>What a material needs from a texture; with a problem the image is -1.</summary>
    private readonly record struct Texture(int Image, bool RepeatU, bool RepeatV, string? Problem)
    {
        public static readonly Texture None = new(-1, true, true, null);
    }

    // Problem says why the material cannot be used; it is reported only when a node places it.
    private readonly record struct Material(
        string Name, double R, double G, double B, double A, Texture Texture, UvTransform Uv, float AlphaCutoff,
        bool DoubleSided, string? Problem)
    {
        public static readonly Material Default = new("", 1, 1, 1, 1, Texture.None, UvTransform.Identity, 0, false, null);
    }

    /// <summary>Counts of the work of one cook, so that tests can bound it without a clock.</summary>
    internal sealed class GlbWork
    {
        public int AccessorReads;
        public int ViewReads;
        public long IndicesRead;
        public long VerticesDecoded;
    }

    private sealed partial class Cook
    {
        private readonly ProcessContext _context;
        private readonly JsonElement _root;
        private readonly ReadOnlyMemory<byte> _binary;
        private readonly GlbWork _work;
        private long _bufferLength;
        private JsonElement[] _accessors = [];
        private JsonElement[] _materialElements = [];
        private JsonElement[] _meshElements = [];
        private JsonElement[] _nodeElements = [];
        // Entries that others can share are parsed once: a property lookup walks the whole JSON object.
        private Accessor?[] _accessorCache = [];
        private BufferView?[] _viewCache = [];
        private Texture?[] _textureCache = [];
        private JsonElement[] _samplers = [];
        private (bool RepeatU, bool RepeatV)?[] _samplerCache = [];
        // What is being read, for error messages; -1 when not applicable.
        private int _node = -1, _mesh = -1, _primitive = -1, _material = -1, _accessor = -1;
        private JsonElement[] _views = [];
        private JsonElement[] _images = [];
        private JsonElement[] _textures = [];
        private Material[] _materials = [];
        private Primitive[][] _meshes = [];

        public Cook(ProcessContext context, JsonElement root, ReadOnlyMemory<byte> binary, GlbWork work)
        {
            _work = work;
            _context = context;
            _root = root;
            _binary = binary;
        }

        private AssetProcessException Fail(string reason)
        {
            var where = new StringBuilder();
            Describe(where, "node", _nodeElements, _node);
            Describe(where, "mesh", _meshElements, _mesh);
            Describe(where, "primitive", [], _primitive);
            Describe(where, "material", _materialElements, _material);
            Describe(where, "accessor", _accessors, _accessor);
            if (where.Length > 0) where.Append(": ");
            return ProcessorSupport.Fail(_context, where.Append(reason).ToString());
        }

        private static void Describe(StringBuilder where, string kind, JsonElement[] elements, int index)
        {
            if (index < 0) return;
            if (where.Length > 0) where.Append(", ");
            where.Append(kind).Append(' ').Append(index);
            if (index >= elements.Length || !elements[index].TryGetProperty("name", out JsonElement name)
                || name.ValueKind != JsonValueKind.String)
            {
                return;
            }
            try
            {
                where.Append(" '").Append(Clean(name.GetString()!)).Append('\'');
            }
            catch (InvalidOperationException)
            {
                // The name is not valid text; the index identifies the entry.
            }
        }

        private void ReadDocument()
        {
            RequireObject(_root, "the glTF root");
            if (!_root.TryGetProperty("asset", out JsonElement asset)
                || !(OptionalString(asset, "version") ?? "").StartsWith("2.", StringComparison.Ordinal))
            {
                throw Fail("only glTF 2.0 is supported");
            }

            foreach (JsonElement extension in Items(_root, "extensionsRequired", 256))
            {
                if (extension.ValueKind != JsonValueKind.String || !extension.ValueEquals(TextureTransform))
                    throw Fail($"required extension '{Clean(extension.ToString())}' is not supported");
            }
            if (Items(_root, "skins", int.MaxValue).Length > 0) throw Fail("skins are not supported");
            if (Items(_root, "animations", int.MaxValue).Length > 0) throw Fail("animations are not supported");

            ReadBuffers();
            _views = Objects(_root, "bufferViews", MaxAccessors);
            _accessors = Objects(_root, "accessors", MaxAccessors);
            for (int i = 0; i < _accessors.Length; i++)
            {
                _accessor = i;
                if (_accessors[i].TryGetProperty("sparse", out _)) throw Fail("sparse accessors are not supported");
            }
            _accessor = -1;
            _accessorCache = new Accessor?[_accessors.Length];
            _viewCache = new BufferView?[_views.Length];

            _images = Objects(_root, "images", MaxImages);
            foreach (JsonElement image in _images)
            {
                if (image.TryGetProperty("uri", out _)) throw Fail("images referenced by URI are not supported, embed them in the .glb");
            }

            _textures = Objects(_root, "textures", MaxImages);
            _textureCache = new Texture?[_textures.Length];
            _samplers = Objects(_root, "samplers", MaxSamplers);
            _samplerCache = new (bool, bool)?[_samplers.Length];
            ReadMaterials();
            ReadMeshes();
        }

        private void ReadBuffers()
        {
            JsonElement[] buffers = Objects(_root, "buffers", 256);
            foreach (JsonElement buffer in buffers)
            {
                if (buffer.TryGetProperty("uri", out _)) throw Fail("external buffers (URI) are not supported");
            }
            if (buffers.Length > 1) throw Fail("more than one buffer is not supported");
            if (buffers.Length == 1)
            {
                _bufferLength = Integer(buffers[0], "byteLength", null, 1, int.MaxValue);
                if (_bufferLength > _binary.Length) throw Fail("buffer is longer than the binary chunk");
            }
        }

        private void ReadMaterials()
        {
            _materialElements = Objects(_root, "materials", MaxMaterials);
            _materials = new Material[_materialElements.Length];
            Span<double> factor = stackalloc double[4];
            for (int i = 0; i < _materials.Length; i++)
            {
                _material = i;
                JsonElement json = _materialElements[i];
                string name = OptionalString(json, "name") ?? "";
                if (Encoding.UTF8.GetByteCount(name) > MeshAsset.MaxMaterialNameBytes)
                    throw Fail($"material name is longer than {MeshAsset.MaxMaterialNameBytes} bytes");

                float cutoff = 0;
                string? problem = null;
                switch (OptionalString(json, "alphaMode") ?? "OPAQUE")
                {
                    case "OPAQUE":
                        break;
                    case "MASK":
                        cutoff = (float)Number(json, "alphaCutoff", 0.5);
                        if (!(cutoff >= 0) || !float.IsFinite(cutoff)) throw Fail("'alphaCutoff' must not be negative");
                        break;
                    case "BLEND":
                        problem = "alpha mode BLEND is not supported (no transparency sorting); use OPAQUE or MASK";
                        break;
                    default:
                        throw Fail("unknown alpha mode");
                }
                bool doubleSided = false;
                if (json.TryGetProperty("doubleSided", out JsonElement sided))
                {
                    if (sided.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) throw Fail("'doubleSided' must be a boolean");
                    doubleSided = sided.GetBoolean();
                }

                factor.Fill(1);
                Texture source = Texture.None;
                UvTransform uv = UvTransform.Identity;
                if (json.TryGetProperty("pbrMetallicRoughness", out JsonElement pbr))
                {
                    RequireObject(pbr, "pbrMetallicRoughness");
                    Numbers(pbr, "baseColorFactor", factor);
                    foreach (double value in factor)
                    {
                        if (value < 0 || value > 1) throw Fail("base colour factor is outside 0..1");
                    }

                    if (pbr.TryGetProperty("baseColorTexture", out JsonElement reference))
                    {
                        RequireObject(reference, "baseColorTexture");
                        int texture = (int)Integer(reference, "index", null, 0, _textures.Length - 1);
                        long texCoord = Integer(reference, "texCoord", 0, 0, int.MaxValue);
                        if (reference.TryGetProperty("extensions", out JsonElement extensions))
                        {
                            RequireObject(extensions, "extensions");
                            if (extensions.TryGetProperty(TextureTransform, out JsonElement transform))
                                (uv, texCoord) = ReadUvTransform(transform, texCoord);
                        }
                        if (texCoord != 0) problem ??= "the base colour texture must use the first uv set (TEXCOORD_0)";
                        source = ReadTexture(texture);
                        problem ??= source.Problem;
                    }
                }
                // Vertex alpha is only kept for MASK; a cutoff of 0 discards nothing, so it is opaque.
                _materials[i] = new Material(
                    name, factor[0], factor[1], factor[2], factor[3], source, uv, cutoff, doubleSided, problem);
            }
            _material = -1;
        }

        private (UvTransform Transform, long TexCoord) ReadUvTransform(JsonElement json, long texCoord)
        {
            RequireObject(json, TextureTransform);
            Span<double> offset = [0, 0];
            Span<double> scale = [1, 1];
            Numbers(json, "offset", offset);
            Numbers(json, "scale", scale);
            double rotation = Number(json, "rotation", 0);
            double cos = DetMath.Cos(rotation), sin = DetMath.Sin(rotation);
            var transform = new UvTransform(cos * scale[0], sin * scale[1], -sin * scale[0], cos * scale[1], offset[0], offset[1]);
            return (transform, Integer(json, "texCoord", texCoord, 0, int.MaxValue));
        }

        private Texture ReadTexture(int index)
        {
            if (_textureCache[index] is Texture known) return known;
            JsonElement texture = _textures[index];
            Texture result;
            if (!texture.TryGetProperty("source", out _) && texture.TryGetProperty("extensions", out JsonElement extensions)
                && extensions.ValueKind == JsonValueKind.Object && FirstName(extensions) is string extension)
            {
                result = Texture.None with
                {
                    Problem = $"texture {index} has an image only through the extension '{Clean(extension)}', "
                        + "which is not supported; export the texture as PNG",
                };
            }
            else
            {
                int image = (int)Integer(texture, "source", null, 0, _images.Length - 1);
                int sampler = (int)Integer(texture, "sampler", -1, 0, _samplers.Length - 1);
                (bool repeatU, bool repeatV) = sampler < 0 ? (true, true) : ReadSampler(sampler);
                result = new Texture(image, repeatU, repeatV, null);
            }
            _textureCache[index] = result;
            return result;
        }

        private (bool RepeatU, bool RepeatV) ReadSampler(int index)
        {
            if (_samplerCache[index] is { } known) return known;
            JsonElement sampler = _samplers[index];
            var result = (Integer(sampler, "wrapS", WrapRepeat, 0, int.MaxValue) == WrapRepeat,
                Integer(sampler, "wrapT", WrapRepeat, 0, int.MaxValue) == WrapRepeat);
            _samplerCache[index] = result;
            return result;
        }

        private static string? FirstName(JsonElement value)
        {
            foreach (JsonProperty property in value.EnumerateObject()) return property.Name;
            return null;
        }

        private void ReadMeshes()
        {
            JsonElement[] meshes = _meshElements = Objects(_root, "meshes", MaxMeshes);
            _meshes = new Primitive[meshes.Length][];
            int total = 0;
            for (int m = 0; m < meshes.Length; m++)
            {
                _mesh = m;
                _primitive = -1;
                if (meshes[m].TryGetProperty("weights", out _)) throw Fail("morph targets are not supported");
                JsonElement[] primitives = Objects(meshes[m], "primitives", MaxPrimitives);
                total += primitives.Length;
                if (total > MaxPrimitives) throw Fail($"more than {MaxPrimitives} primitives");

                _meshes[m] = new Primitive[primitives.Length];
                for (int p = 0; p < primitives.Length; p++)
                {
                    _primitive = p;
                    JsonElement primitive = primitives[p];
                    if (primitive.TryGetProperty("targets", out _)) throw Fail("morph targets are not supported");
                    long mode = Integer(primitive, "mode", 4, 0, int.MaxValue);
                    if (mode != 4) throw Fail($"primitive mode {mode} is not supported, only triangles (4)");
                    if (!primitive.TryGetProperty("attributes", out JsonElement attributes))
                        throw Fail("primitive has no attributes");
                    RequireObject(attributes, "attributes");

                    int last = _accessors.Length - 1;
                    _meshes[m][p] = new Primitive(
                        (int)Integer(attributes, "POSITION", null, 0, last),
                        (int)Integer(attributes, "NORMAL", -1, 0, last),
                        (int)Integer(attributes, "TEXCOORD_0", -1, 0, last),
                        (int)Integer(attributes, "COLOR_0", -1, 0, last),
                        (int)Integer(primitive, "indices", -1, 0, last),
                        (int)Integer(primitive, "material", -1, 0, _materials.Length - 1));
                }
            }
            _mesh = _primitive = -1;
        }

        /// <summary>Byte range of a buffer view inside the binary chunk, validated once.</summary>
        private BufferView View(int index)
        {
            if (_viewCache[index] is BufferView known) return known;
            _work.ViewReads++;
            JsonElement view = _views[index];
            Integer(view, "buffer", null, 0, 0);
            long offset = Integer(view, "byteOffset", 0, 0, int.MaxValue);
            long length = Integer(view, "byteLength", null, 1, int.MaxValue);
            if (offset + length > _bufferLength) throw Fail($"buffer view {index} exceeds the buffer");
            var result = new BufferView((int)offset, (int)length, (int)Integer(view, "byteStride", 0, 4, 252));
            _viewCache[index] = result;
            return result;
        }

        private Accessor ReadAccessor(int index)
        {
            if (_accessorCache[index] is Accessor known) return known;
            _work.AccessorReads++;
            _accessor = index;
            JsonElement accessor = _accessors[index];
            if (!accessor.TryGetProperty("bufferView", out _)) throw Fail("accessor without a buffer view is not supported");
            BufferView view = View((int)Integer(accessor, "bufferView", null, 0, _views.Length - 1));

            int componentType = (int)Integer(accessor, "componentType", null, 0, int.MaxValue);
            int componentSize = componentType switch
            {
                TypeByte => 1,
                TypeShort => 2,
                TypeInt or TypeFloat => 4,
                _ => throw Fail($"accessor component type {componentType} is not supported"),
            };
            int components = OptionalString(accessor, "type") switch
            {
                "SCALAR" => 1,
                "VEC2" => 2,
                "VEC3" => 3,
                "VEC4" => 4,
                _ => throw Fail("accessor type is not supported"),
            };
            bool normalized = accessor.TryGetProperty("normalized", out JsonElement flag) && flag.ValueKind == JsonValueKind.True;

            int elementSize = componentSize * components;
            int stride = view.Stride == 0 ? elementSize : view.Stride;
            if (stride < elementSize) throw Fail("byte stride is smaller than the element");
            long offset = Integer(accessor, "byteOffset", 0, 0, int.MaxValue);
            long count = Integer(accessor, "count", null, 1, MeshAsset.MaxIndices);
            if (offset + stride * (count - 1) + elementSize > view.Length) throw Fail("accessor exceeds its buffer view");

            var result = new Accessor(index, view.Offset + (int)offset, stride, (int)count, componentType, components, normalized);
            _accessorCache[index] = result;
            _accessor = -1;
            return result;
        }

        private double Number(JsonElement parent, string name, double fallback)
        {
            if (!parent.TryGetProperty(name, out JsonElement element)) return fallback;
            if (element.ValueKind != JsonValueKind.Number || !element.TryGetDouble(out double value) || !double.IsFinite(value))
                throw Fail($"'{name}' is not a finite number");
            return value;
        }

        private void RequireObject(JsonElement element, string what)
        {
            if (element.ValueKind != JsonValueKind.Object) throw Fail($"{what} must be an object");
        }

        /// <summary>The elements of an optional array property.</summary>
        private JsonElement[] Items(JsonElement parent, string name, int max)
        {
            RequireObject(parent, $"the parent of '{name}'");
            if (!parent.TryGetProperty(name, out JsonElement array)) return [];
            if (array.ValueKind != JsonValueKind.Array) throw Fail($"'{name}' must be an array");
            int length = array.GetArrayLength();
            if (length > max) throw Fail($"'{name}' has {length} entries, the limit is {max}");

            // Indexing a JsonElement array walks it, so the elements are copied out once.
            var items = new JsonElement[length];
            int i = 0;
            foreach (JsonElement item in array.EnumerateArray()) items[i++] = item;
            return items;
        }

        private JsonElement[] Objects(JsonElement parent, string name, int max)
        {
            JsonElement[] items = Items(parent, name, max);
            foreach (JsonElement item in items) RequireObject(item, $"every entry of '{name}'");
            return items;
        }

        /// <summary>
        /// An integer property in <paramref name="min"/>..<paramref name="max"/>. A missing property gives
        /// <paramref name="fallback"/>, or fails when there is none.
        /// </summary>
        private long Integer(JsonElement parent, string name, long? fallback, long min, long max)
        {
            RequireObject(parent, $"the parent of '{name}'");
            if (!parent.TryGetProperty(name, out JsonElement element))
                return fallback ?? throw Fail($"'{name}' is missing");
            if (element.ValueKind != JsonValueKind.Number || !element.TryGetInt64(out long value) || value < min || value > max)
                throw Fail($"'{name}' is not a valid value or index");
            return value;
        }

        /// <summary>Reads an optional array of exactly as many finite numbers as <paramref name="target"/> holds.</summary>
        private bool Numbers(JsonElement parent, string name, Span<double> target)
        {
            if (!parent.TryGetProperty(name, out _)) return false;
            JsonElement[] items = Items(parent, name, target.Length);
            if (items.Length != target.Length) throw Fail($"'{name}' needs {target.Length} numbers");
            for (int i = 0; i < items.Length; i++)
            {
                if (items[i].ValueKind != JsonValueKind.Number || !items[i].TryGetDouble(out double value) || !double.IsFinite(value))
                    throw Fail($"'{name}' holds a value that is not a finite number");
                target[i] = value;
            }
            return true;
        }

        private string? OptionalString(JsonElement parent, string name)
        {
            RequireObject(parent, $"the parent of '{name}'");
            if (!parent.TryGetProperty(name, out JsonElement element)) return null;
            if (element.ValueKind != JsonValueKind.String) throw Fail($"'{name}' must be a string");
            return element.GetString();
        }
    }
}
