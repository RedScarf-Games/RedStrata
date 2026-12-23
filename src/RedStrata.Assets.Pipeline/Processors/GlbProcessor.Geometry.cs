using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text.Json;
using RedStrata.Assets;
using RedStrata.Assets.Images;
using RedStrata.Assets.Pipeline.Cooking;
using RedStrata.Assets.Pipeline.Images;
using RedStrata.Core.Determinism;
using RedStrata.Core.Mathematics;
using RedStrata.Core.Serialization;

namespace RedStrata.Assets.Pipeline.Processors;

public sealed partial class GlbProcessor
{
    /// <summary>A 3x4 affine transform; the columns X, Y, Z are the images of the axes and T is the translation.</summary>
    private readonly record struct Affine(Double3 X, Double3 Y, Double3 Z, Double3 T)
    {
        public static readonly Affine Identity = new(new Double3(1, 0, 0), new Double3(0, 1, 0), new Double3(0, 0, 1), default);

        public Double3 Direction(Double3 v) => X * v.X + Y * v.Y + Z * v.Z;
        public Double3 Point(Double3 v) => Direction(v) + T;
        public Affine Then(in Affine child) => new(Direction(child.X), Direction(child.Y), Direction(child.Z), Point(child.T));
        public double Determinant => Double3.Dot(X, Double3.Cross(Y, Z));
    }

    private readonly record struct Node(Affine Local, int Mesh, int[] Children, bool Solid);

    // The validated data of one primitive, resolved once however often it is placed. Source holds the vertices the
    // triangles use, as positions in the accessors, in the order of first use; Corners holds three entries per triangle,
    // each a position in Source.
    private sealed record Geometry(
        Accessor Position, Accessor? Normal, Accessor? TexCoord, Accessor? Color, int[] Source, int[] Corners);

    /// <summary>One primitive as placed by one node.</summary>
    private readonly record struct Instance(
        Affine World, double Determinant, Geometry Geometry, int Material, int Node, int Mesh, int Primitive, int Order);

    /// <summary>Rounding slack for uv that a clamping or mirroring sampler may use.</summary>
    private const double UvSlack = 1e-5;

    /// <summary>Nodes with this start of their name are collision boxes.</summary>
    private const string SolidPrefix = "solid:";

    /// <summary>How far in metres a vertex of a solid: mesh may be from the corner of its box.</summary>
    private const double SolidTolerance = 0.001;

    /// <summary>Most indices of one solid: mesh. A box needs 36.</summary>
    private const int MaxSolidIndices = 384;

    private sealed partial class Cook
    {
        private readonly List<Instance> _instances = new();
        private readonly List<Aabb> _solids = new();
        private readonly Double3[] _solidPoints = new Double3[MaxSolidIndices];
        private int _vertexTotal;
        private int _indexTotal;
        private Geometry?[][] _geometry = [];
        private int[] _remap = [];
        private MeshVertex[] _scratch = [];

        public byte[] Run()
        {
            ReadDocument();
            PlaceNodes();
            if (_instances.Count == 0) throw Fail($"the scene has no triangles to draw ({SolidPrefix} nodes are not drawn)");

            // One submesh per material, so the primitives of a material are put next to each other.
            _instances.Sort(static (a, b) => a.Material != b.Material ? a.Material.CompareTo(b.Material) : a.Order.CompareTo(b.Order));
            int image = FindImage();

            var vertices = new MeshVertex[_vertexTotal];
            var indices = new uint[_indexTotal];
            var submeshes = new List<MeshSubmesh>();
            int vertexCount = 0, indexCount = 0, first = 0;
            for (int i = 0; i < _instances.Count; i++)
            {
                Instance instance = _instances[i];
                Append(instance, vertices, indices, ref vertexCount, ref indexCount);
                if (i + 1 == _instances.Count || _instances[i + 1].Material != instance.Material)
                {
                    bool known = instance.Material >= 0;
                    Material material = known ? _materials[instance.Material] : Material.Default;
                    submeshes.Add(new MeshSubmesh(first, indexCount - first, material.Name, material.Texture.Image >= 0,
                        material.AlphaCutoff, material.DoubleSided));
                    first = indexCount;
                }
            }

            return Write(vertices, indices, submeshes, _solids, image < 0 ? [] : CookImage(image));
        }

        // -- Nodes -----------------------------------------------------------------------------------

        private void PlaceNodes()
        {
            JsonElement[] json = _nodeElements = Objects(_root, "nodes", MaxNodes);
            _geometry = new Geometry?[_meshes.Length][];
            var nodes = new Node[json.Length];
            var parents = new int[json.Length];
            Array.Fill(parents, -1);
            for (int i = 0; i < nodes.Length; i++)
            {
                _node = i;
                if (json[i].TryGetProperty("skin", out _)) throw Fail("skins are not supported");
                if (json[i].TryGetProperty("weights", out _)) throw Fail("morph targets are not supported");

                JsonElement[] children = Items(json[i], "children", MaxNodes);
                var indices = new int[children.Length];
                for (int c = 0; c < children.Length; c++)
                {
                    if (children[c].ValueKind != JsonValueKind.Number || !children[c].TryGetInt32(out int child)
                        || child < 0 || child >= nodes.Length)
                    {
                        throw Fail("node child is not a valid index");
                    }
                    if (parents[child] >= 0)
                    {
                        _node = child;
                        throw Fail("a node has two parents (or is listed twice)");
                    }
                    parents[child] = i;
                    indices[c] = child;
                }
                bool solid = (OptionalString(json[i], "name") ?? "").StartsWith(SolidPrefix, StringComparison.Ordinal);
                nodes[i] = new Node(Transform(json[i]), (int)Integer(json[i], "mesh", -1, 0, _meshes.Length - 1), indices, solid);
            }

            for (int i = 0; i < nodes.Length; i++)
            {
                _node = i;
                int depth = 0;
                for (int up = parents[i]; up >= 0; up = parents[up])
                {
                    if (up == i) throw Fail("the node hierarchy has a cycle");
                    if (++depth >= MaxNodeDepth) throw Fail($"the node hierarchy is deeper than {MaxNodeDepth} levels (or has a cycle)");
                }
            }

            _node = -1;

            // Each node has at most one parent and there are no cycles, so this visits every node at most once.
            var stack = new Stack<(int Node, Affine Parent)>();
            int[] roots = Roots(parents);
            for (int i = roots.Length - 1; i >= 0; i--) stack.Push((roots[i], Affine.Identity));
            while (stack.TryPop(out (int Node, Affine Parent) entry))
            {
                Node node = nodes[entry.Node];
                // A scale of zero on all axes is how a part of a model is hidden.
                if (node.Local.X == default && node.Local.Y == default && node.Local.Z == default) continue;
                Affine world = entry.Parent.Then(node.Local);
                if (node.Mesh >= 0)
                {
                    if (node.Solid) PlaceSolid(entry.Node, node.Mesh, world);
                    else Place(entry.Node, node.Mesh, world);
                }
                for (int i = node.Children.Length - 1; i >= 0; i--) stack.Push((node.Children[i], world));
            }
        }

        /// <summary>The roots of the default scene, or every node without a parent when the file has no scenes.</summary>
        private int[] Roots(int[] parents)
        {
            JsonElement[] scenes = Objects(_root, "scenes", MaxNodes);
            var roots = new List<int>();
            if (scenes.Length == 0)
            {
                for (int i = 0; i < parents.Length; i++)
                {
                    if (parents[i] < 0) roots.Add(i);
                }
                return roots.ToArray();
            }

            var listed = new bool[parents.Length];
            JsonElement scene = scenes[Integer(_root, "scene", 0, 0, scenes.Length - 1)];
            foreach (JsonElement item in Items(scene, "nodes", MaxNodes))
            {
                if (item.ValueKind != JsonValueKind.Number || !item.TryGetInt32(out int node) || node < 0 || node >= parents.Length)
                    throw Fail("scene node is not a valid index");
                if (parents[node] >= 0 || listed[node])
                {
                    _node = node;
                    throw Fail("a scene lists a child node or the same node twice");
                }
                listed[node] = true;
                roots.Add(node);
            }
            return roots.ToArray();
        }

        private Affine Transform(JsonElement node)
        {
            Span<double> m = stackalloc double[16];
            if (Numbers(node, "matrix", m))
            {
                if (node.TryGetProperty("translation", out _) || node.TryGetProperty("rotation", out _) || node.TryGetProperty("scale", out _))
                    throw Fail("a node has both a matrix and translation, rotation or scale");
                if (m[3] != 0 || m[7] != 0 || m[11] != 0 || m[15] != 1) throw Fail("a node matrix is not affine");
                return new Affine(new Double3(m[0], m[1], m[2]), new Double3(m[4], m[5], m[6]),
                    new Double3(m[8], m[9], m[10]), new Double3(m[12], m[13], m[14]));
            }

            Span<double> t = [0, 0, 0];
            Span<double> r = [0, 0, 0, 1];
            Span<double> s = [1, 1, 1];
            Numbers(node, "translation", t);
            Numbers(node, "rotation", r);
            Numbers(node, "scale", s);

            double length = Math.Sqrt(r[0] * r[0] + r[1] * r[1] + r[2] * r[2] + r[3] * r[3]);
            if (!(length > 0) || !double.IsFinite(length)) throw Fail("a node rotation is not a usable quaternion");
            double x = r[0] / length, y = r[1] / length, z = r[2] / length, w = r[3] / length;
            return new Affine(
                new Double3(1 - 2 * (y * y + z * z), 2 * (x * y + z * w), 2 * (x * z - y * w)) * s[0],
                new Double3(2 * (x * y - z * w), 1 - 2 * (x * x + z * z), 2 * (y * z + x * w)) * s[1],
                new Double3(2 * (x * z + y * w), 2 * (y * z - x * w), 1 - 2 * (x * x + y * y)) * s[2],
                new Double3(t[0], t[1], t[2]));
        }

        /// <summary>Adds the primitives of a mesh and counts them against the limits before the output is allocated.</summary>
        private void Place(int node, int mesh, in Affine world)
        {
            double determinant = Enter(node, mesh, world);
            Primitive[] primitives = _meshes[mesh];
            Geometry?[] resolved = _geometry[mesh] ??= new Geometry?[primitives.Length];
            for (int p = 0; p < primitives.Length; p++)
            {
                _primitive = p;
                if (_instances.Count >= MaxInstances) throw Fail($"more than {MaxInstances} placed primitives");

                int material = primitives[p].Material;
                if (material >= 0 && _materials[material].Problem is string problem)
                {
                    _material = material;
                    throw Fail(problem);
                }
                Geometry geometry = resolved[p] ??= Resolve(primitives[p]);
                // Flat normals need separate vertices for every triangle.
                int vertexCount = geometry.Normal is null ? geometry.Corners.Length : geometry.Source.Length;
                int indexCount = geometry.Corners.Length;
                if (vertexCount > MeshAsset.MaxVertices - _vertexTotal) throw Fail($"more than {MeshAsset.MaxVertices} vertices");
                if (indexCount > MeshAsset.MaxIndices - _indexTotal) throw Fail($"more than {MeshAsset.MaxIndices} indices");
                _vertexTotal += vertexCount;
                _indexTotal += indexCount;

                _instances.Add(new Instance(world, determinant, geometry, material, node, mesh, p, _instances.Count));
            }
            _node = _mesh = _primitive = -1;
        }

        /// <summary>Starts the work on the mesh of a node and returns the determinant of its transform.</summary>
        private double Enter(int node, int mesh, in Affine world)
        {
            _node = node;
            double determinant = world.Determinant;
            if (determinant == 0 || !double.IsFinite(determinant))
                throw Fail("the node transform is singular (zero scale on some axes) or not finite");
            _mesh = mesh;
            return determinant;
        }

        // -- Solids ----------------------------------------------------------------------------------

        /// <summary>Turns the mesh of a solid: node into a box. Only positions and indices are read.</summary>
        private void PlaceSolid(int node, int mesh, in Affine world)
        {
            Enter(node, mesh, world);
            if (_solids.Count >= MeshAsset.MaxSolids) throw Fail($"more than {MeshAsset.MaxSolids} {SolidPrefix} boxes");

            Primitive[] primitives = _meshes[mesh];
            int total = 0;
            var min = new Double3(double.MaxValue, double.MaxValue, double.MaxValue);
            Double3 max = -min;
            for (int p = 0; p < primitives.Length; p++)
            {
                _primitive = p;
                Accessor position = Attribute(primitives[p].Position, "POSITION", 3, 3, floatOnly: true)!.Value;
                Accessor? indices = IndexAccessor(primitives[p]);
                int count = indices?.Count ?? position.Count;
                if (count % 3 != 0) throw Fail("the index count of a primitive is not a multiple of three");
                if (count > MaxSolidIndices - total)
                    throw Fail($"a {SolidPrefix} mesh has more than {MaxSolidIndices / 3} triangles; a box needs 12");

                for (int i = 0; i < count; i++)
                {
                    int vertex = i;
                    if (indices is Accessor index)
                    {
                        _accessor = index.Index;
                        vertex = Index(index, i, position.Count);
                        _accessor = -1;
                    }
                    Double3 point = world.Point(Vector(position, vertex));
                    if (!float.IsFinite((float)point.X) || !float.IsFinite((float)point.Y) || !float.IsFinite((float)point.Z))
                        throw Fail("a transformed position is not finite");
                    _solidPoints[total++] = point;
                    min = Double3.Min(min, point);
                    max = Double3.Max(max, point);
                }
            }
            _primitive = -1;

            CheckBox(_solidPoints.AsSpan(0, total), min, max);
            _solids.Add(new Aabb(
                new Double3((float)min.X, (float)min.Y, (float)min.Z), new Double3((float)max.X, (float)max.Y, (float)max.Z)));
            _node = _mesh = -1;
        }

        /// <summary>
        /// Refuses triangles that are not the surface of the box from <paramref name="min"/> to <paramref name="max"/>. The
        /// bounding box alone would turn a turned wall or a ramp into a much larger obstacle without a word.
        /// </summary>
        private void CheckBox(ReadOnlySpan<Double3> points, Double3 min, Double3 max)
        {
            Double3 size = max - min;
            if (!(size.X > 2 * SolidTolerance && size.Y > 2 * SolidTolerance && size.Z > 2 * SolidTolerance))
                throw NotABox("it is flat or thinner than 2 mm");

            // Corners are numbered by three bits: at the upper end of X, of Y, of Z. Each face has four bits, one for each
            // of the four triangles of its corners, named by the corner the triangle leaves out.
            int covered = 0;
            for (int i = 0; i + 2 < points.Length; i += 3)
            {
                int a = Corner(points[i], min, max), b = Corner(points[i + 1], min, max), c = Corner(points[i + 2], min, max);
                if (a == b || a == c || b == c) continue;
                int shared = ~((a ^ b) | (a ^ c)) & 7;
                if (shared == 0) throw NotABox("a triangle goes through its inside");
                int axis = shared >> 1; // 1, 2, 4 become 0, 1, 2
                int face = axis * 2 + ((a >> axis) & 1);
                int missing = OnFace(a, axis) ^ OnFace(b, axis) ^ OnFace(c, axis);
                covered |= 1 << (face * 4 + missing);
            }

            for (int face = 0; face < 6; face++)
            {
                // Two triangles close a face when they leave out opposite corners: 0 and 3, or 1 and 2.
                int triangles = covered >> (face * 4);
                if ((triangles & 0b1001) != 0b1001 && (triangles & 0b0110) != 0b0110) throw NotABox("a side is open");
            }
        }

        /// <summary>The number of a corner within a face across <paramref name="axis"/>: the other two bits.</summary>
        private static int OnFace(int corner, int axis) => (corner & ((1 << axis) - 1)) | ((corner >> (axis + 1)) << axis);

        private int Corner(Double3 p, Double3 min, Double3 max) =>
            End(p.X, min.X, max.X) | (End(p.Y, min.Y, max.Y) << 1) | (End(p.Z, min.Z, max.Z) << 2);

        private int End(double value, double low, double high)
        {
            if (value - low <= SolidTolerance) return 0;
            if (high - value <= SolidTolerance) return 1;
            throw NotABox("a vertex is not at a corner");
        }

        private AssetProcessException NotABox(string reason) =>
            Fail($"a {SolidPrefix} mesh must be an axis-aligned box after all transforms, but {reason}");

        // -- Primitives ------------------------------------------------------------------------------

        private Accessor? IndexAccessor(in Primitive primitive)
        {
            if (primitive.Indices < 0) return null;
            Accessor a = ReadAccessor(primitive.Indices);
            _accessor = a.Index;
            if (a.Components != 1 || a.ComponentType == TypeFloat || a.Normalized)
                throw Fail("indices must be unsigned integer scalars");
            _accessor = -1;
            return a;
        }

        private Geometry Resolve(in Primitive primitive)
        {
            Accessor position = Attribute(primitive.Position, "POSITION", 3, 3, floatOnly: true)!.Value;
            Accessor? normal = Attribute(primitive.Normal, "NORMAL", 3, 3, floatOnly: true);
            // Without a texture the uv means nothing, and leftovers of it are not worth refusing a file for.
            bool textured = primitive.Material >= 0 && _materials[primitive.Material].Texture.Image >= 0;
            Accessor? texCoord = textured ? Attribute(primitive.TexCoord, "TEXCOORD_0", 2, 2, floatOnly: false) : null;
            Accessor? color = Attribute(primitive.Color, "COLOR_0", 3, 4, floatOnly: false);
            if (normal?.Count is int n && n != position.Count
                || texCoord?.Count is int u && u != position.Count
                || color?.Count is int c && c != position.Count)
            {
                throw Fail("vertex attributes have different counts");
            }
            if (textured && texCoord is null)
                throw Fail("a textured primitive has no TEXCOORD_0");

            Accessor? indices = IndexAccessor(primitive);

            int count = indices?.Count ?? position.Count;
            if (count % 3 != 0) throw Fail("the index count of a primitive is not a multiple of three");
            // Checked before the indices are read, so reading them is bounded by the output.
            if (count > MeshAsset.MaxIndices - _indexTotal) throw Fail($"more than {MeshAsset.MaxIndices} indices");

            var corners = new int[count];
            if (indices is not Accessor index)
            {
                if (count > MeshAsset.MaxVertices) throw Fail($"more than {MeshAsset.MaxVertices} vertices");
                for (int i = 0; i < count; i++) corners[i] = i;
                return new Geometry(position, normal, texCoord, color, corners, corners);
            }

            // Only the vertices in use are copied; a shared buffer may hold many more.
            if (_remap.Length < position.Count)
            {
                _remap = new int[Math.Max(position.Count, _remap.Length * 2)];
                Array.Fill(_remap, -1);
            }
            var source = new int[Math.Min(count, position.Count)];
            int used = 0;
            _accessor = index.Index;
            for (int i = 0; i < count; i++)
            {
                int vertex = Index(index, i, position.Count);
                if (_remap[vertex] < 0)
                {
                    _remap[vertex] = used;
                    source[used++] = vertex;
                }
                corners[i] = _remap[vertex];
            }
            _accessor = -1;
            _work.IndicesRead += count;
            for (int i = 0; i < used; i++) _remap[source[i]] = -1;
            Array.Resize(ref source, used);
            return new Geometry(position, normal, texCoord, color, source, corners);
        }

        private Accessor? Attribute(int index, string name, int minComponents, int maxComponents, bool floatOnly)
        {
            if (index < 0) return null;
            Accessor a = ReadAccessor(index);
            bool typeOk = a.ComponentType == TypeFloat
                || (!floatOnly && a.Normalized && a.ComponentType is TypeByte or TypeShort);
            if (!typeOk || a.Components < minComponents || a.Components > maxComponents)
            {
                _accessor = index;
                throw Fail($"{name} has an unsupported accessor format");
            }
            return a;
        }

        // -- Vertices --------------------------------------------------------------------------------

        private void Append(in Instance instance, MeshVertex[] vertices, uint[] indices, ref int vertexCount, ref int indexCount)
        {
            _node = instance.Node;
            _mesh = instance.Mesh;
            _primitive = instance.Primitive;
            Geometry geometry = instance.Geometry;
            int count = geometry.Source.Length;
            if (_scratch.Length < count) _scratch = new MeshVertex[count];
            Material material = instance.Material >= 0 ? _materials[instance.Material] : Material.Default;
            Decode(instance, material, _scratch.AsSpan(0, count));

            bool mirrored = instance.Determinant < 0;
            bool flat = geometry.Normal is null;
            int baseVertex = vertexCount;
            if (!flat)
            {
                _scratch.AsSpan(0, count).CopyTo(vertices.AsSpan(vertexCount));
                vertexCount += count;
            }

            Span<int> corner = stackalloc int[3];
            for (int i = 0; i < geometry.Corners.Length; i += 3)
            {
                geometry.Corners.AsSpan(i, 3).CopyTo(corner);
                // A mirrored transform turns the triangle inside out.
                if (mirrored) (corner[1], corner[2]) = (corner[2], corner[1]);

                if (flat)
                {
                    FlatTriangle(_scratch[corner[0]], _scratch[corner[1]], _scratch[corner[2]], vertices.AsSpan(vertexCount, 3));
                    for (int k = 0; k < 3; k++) indices[indexCount++] = (uint)vertexCount++;
                }
                else
                {
                    for (int k = 0; k < 3; k++) indices[indexCount++] = (uint)(baseVertex + corner[k]);
                }
            }

            _node = _mesh = _primitive = -1;
        }

        private ReadOnlySpan<byte> Element(in Accessor a, int i) => _binary.Span[(a.Offset + a.Stride * i)..];

        private int Index(in Accessor a, int i, int vertexCount)
        {
            ReadOnlySpan<byte> data = Element(a, i);
            uint value = a.ComponentType switch
            {
                TypeByte => data[0],
                TypeShort => BinaryPrimitives.ReadUInt16LittleEndian(data),
                _ => BinaryPrimitives.ReadUInt32LittleEndian(data),
            };
            if (value >= (uint)vertexCount) throw Fail("an index points outside the vertices");
            return (int)value;
        }

        private double Component(in Accessor a, int element, int component)
        {
            ReadOnlySpan<byte> data = Element(a, element);
            double value = a.ComponentType switch
            {
                TypeByte => data[component] / 255.0,
                TypeShort => BinaryPrimitives.ReadUInt16LittleEndian(data[(component * 2)..]) / 65535.0,
                _ => BinaryPrimitives.ReadSingleLittleEndian(data[(component * 4)..]),
            };
            if (!double.IsFinite(value))
            {
                _accessor = a.Index;
                throw Fail("vertex data holds a value that is not finite");
            }
            return value;
        }

        private Double3 Vector(in Accessor a, int element) =>
            new(Component(a, element, 0), Component(a, element, 1), Component(a, element, 2));

        private void Decode(in Instance instance, in Material material, Span<MeshVertex> target)
        {
            Affine m = instance.World;
            // The cofactor matrix transforms normals correctly under any scale; its sign follows the determinant.
            double sign = instance.Determinant < 0 ? -1 : 1;
            var normals = new Affine(Double3.Cross(m.Y, m.Z) * sign, Double3.Cross(m.Z, m.X) * sign, Double3.Cross(m.X, m.Y) * sign, default);

            Geometry geometry = instance.Geometry;
            _work.VerticesDecoded += target.Length;
            for (int i = 0; i < target.Length; i++)
            {
                int source = geometry.Source[i];
                Double3 position = m.Point(Vector(geometry.Position, source));
                float x = (float)position.X, y = (float)position.Y, z = (float)position.Z;
                if (!float.IsFinite(x) || !float.IsFinite(y) || !float.IsFinite(z))
                    throw Fail("a transformed position is not finite");

                Double3 normal = geometry.Normal is Accessor n ? normals.Direction(Vector(n, source)) : default;

                float u = 0, v = 0;
                if (geometry.TexCoord is Accessor uv)
                    (u, v) = TextureCoordinate(instance.Material, material, Component(uv, source, 0), Component(uv, source, 1));

                double r = material.R, g = material.G, b = material.B, alpha = material.A;
                if (geometry.Color is Accessor c)
                {
                    r *= Component(c, source, 0);
                    g *= Component(c, source, 1);
                    b *= Component(c, source, 2);
                    if (c.Components == 4) alpha *= Component(c, source, 3);
                }
                if (material.AlphaCutoff == 0) alpha = 1;
                uint color = Srgb(r) | (Srgb(g) << 8) | (Srgb(b) << 16) | (Unorm(alpha) << 24);

                target[i] = WithNormal(new MeshVertex(x, y, z, 0, 0, 0, u, v, color), normal);
            }
        }

        private (float U, float V) TextureCoordinate(int index, in Material material, double sourceU, double sourceV)
        {
            UvTransform t = material.Uv;
            double u = t.A * sourceU + t.B * sourceV + t.X;
            double v = t.C * sourceU + t.D * sourceV + t.Y;
            if (!float.IsFinite((float)u) || !float.IsFinite((float)v)) throw Fail("a transformed texture coordinate is not finite");

            // Textures always repeat at run time, which looks the same only while the uv stays inside the texture.
            if (!material.Texture.RepeatU && (u < -UvSlack || u > 1 + UvSlack)
                || !material.Texture.RepeatV && (v < -UvSlack || v > 1 + UvSlack))
            {
                _material = index;
                throw Fail("the texture sampler clamps or mirrors and the uv leaves 0..1; only repeat is supported");
            }
            return ((float)u, (float)v);
        }

        private void FlatTriangle(in MeshVertex a, in MeshVertex b, in MeshVertex c, Span<MeshVertex> target)
        {
            var origin = new Double3(a.X, a.Y, a.Z);
            Double3 normal = Double3.Cross(new Double3(b.X, b.Y, b.Z) - origin, new Double3(c.X, c.Y, c.Z) - origin);
            target[0] = WithNormal(a, normal);
            target[1] = WithNormal(b, normal);
            target[2] = WithNormal(c, normal);
        }

        /// <summary>The vertex with the direction of <paramref name="normal"/>; a zero vector points up.</summary>
        private MeshVertex WithNormal(in MeshVertex v, Double3 normal)
        {
            if (!double.IsFinite(normal.X) || !double.IsFinite(normal.Y) || !double.IsFinite(normal.Z))
                throw Fail("a transformed normal is not finite");

            // Scaled by the largest component first, so that squaring cannot overflow or underflow.
            double largest = Math.Max(Math.Abs(normal.X), Math.Max(Math.Abs(normal.Y), Math.Abs(normal.Z)));
            double x = 0, y = 1, z = 0;
            if (largest > 0)
            {
                x = normal.X / largest;
                y = normal.Y / largest;
                z = normal.Z / largest;
                double length = Math.Sqrt(x * x + y * y + z * z);
                x /= length;
                y /= length;
                z /= length;
            }
            return new MeshVertex(v.X, v.Y, v.Z, Snorm(x), Snorm(y), Snorm(z), v.U, v.V, v.Color);
        }

        private static sbyte Snorm(double value) => (sbyte)Math.Round(value * 127.0);

        private static uint Unorm(double value) => (uint)Math.Round(Math.Clamp(value, 0, 1) * 255.0);

        /// <summary>Encodes a linear colour value the way texture bytes are encoded.</summary>
        private static uint Srgb(double linear)
        {
            double v = Math.Clamp(linear, 0, 1);
            return Unorm(v <= 0.0031308 ? v * 12.92 : 1.055 * DetMath.Pow(v, 1.0 / 2.4) - 0.055);
        }

        // -- Texture and output ----------------------------------------------------------------------

        /// <summary>The image of the base colour texture of the placed materials, or -1.</summary>
        private int FindImage()
        {
            int image = -1;
            foreach (Instance instance in _instances)
            {
                if (instance.Material < 0 || _materials[instance.Material].Texture.Image < 0) continue;
                if (image >= 0 && _materials[instance.Material].Texture.Image != image)
                {
                    _material = instance.Material;
                    throw Fail("materials use different base colour textures; only one texture per file is supported");
                }
                image = _materials[instance.Material].Texture.Image;
            }
            return image;
        }

        /// <summary>Decodes the embedded PNG into a cooked texture payload with mips.</summary>
        private byte[] CookImage(int index)
        {
            JsonElement image = _images[index];
            string? mimeType = OptionalString(image, "mimeType");
            if (mimeType == "image/jpeg") throw Jpeg(index);
            if (mimeType is not (null or "image/png"))
                throw Fail($"image {index} is '{Clean(mimeType)}'; only PNG is supported, export the texture as PNG");

            BufferView view = View((int)Integer(image, "bufferView", null, 0, _views.Length - 1));
            ReadOnlySpan<byte> png = _binary.Span.Slice(view.Offset, view.Length);
            if (png.Length >= 2 && png[0] == 0xFF && png[1] == 0xD8) throw Jpeg(index);
            const int Max = MeshAsset.MaxTextureSize;
            if (Png.TryReadSize(png, out int width, out int height) && (width > Max || height > Max))
                throw Fail($"the base colour texture is {width}x{height}, the limit is {Max}x{Max}");

            RgbaImage decoded;
            try
            {
                decoded = Png.Decode(png, (long)Max * Max);
            }
            catch (Exception ex) when (ex is not AssetProcessException)
            {
                throw new AssetProcessException(_context.RelativePath, "base colour PNG decode failed: " + Clean(ex.Message, 200), ex);
            }
            if (decoded.Width > Max || decoded.Height > Max)
                throw Fail($"the base colour texture is {decoded.Width}x{decoded.Height}, the limit is {Max}x{Max}");
            if (!UsesTextureAlpha())
            {
                // Opaque materials ignore the alpha of the texture, so it is not left there to be tested by mistake.
                for (int i = 3; i < decoded.Pixels.Length; i += 4) decoded.Pixels[i] = 255;
            }
            return new Rgba8Encoder().Encode(decoded, srgb: true);
        }

        private bool UsesTextureAlpha()
        {
            foreach (Instance instance in _instances)
            {
                if (instance.Material >= 0 && _materials[instance.Material] is { Texture.Image: >= 0, AlphaCutoff: > 0 }) return true;
            }
            return false;
        }

        private AssetProcessException Jpeg(int index) =>
            Fail($"image {index} is a JPEG; only PNG is supported, export the texture as PNG");

        private static byte[] Write(MeshVertex[] vertices, uint[] indices, List<MeshSubmesh> submeshes, List<Aabb> solids, byte[] texture)
        {
            Double3 min = new(vertices[0].X, vertices[0].Y, vertices[0].Z);
            Double3 max = min;
            foreach (ref readonly MeshVertex v in vertices.AsSpan())
            {
                var p = new Double3(v.X, v.Y, v.Z);
                min = Double3.Min(min, p);
                max = Double3.Max(max, p);
            }

            int size = 64 + solids.Count * 24 + submeshes.Count * (16 + MeshAsset.MaxMaterialNameBytes)
                + vertices.Length * MeshVertex.Size + indices.Length * sizeof(uint) + texture.Length;
            using var writer = new ByteWriter(size);
            writer.WriteU32(MeshLoader.FormatVersion);
            writer.WriteU32((uint)vertices.Length);
            writer.WriteU32((uint)indices.Length);
            writer.WriteU32((uint)submeshes.Count);
            writer.WriteU32((uint)texture.Length);
            writer.WriteU32((uint)solids.Count);
            writer.WriteF32((float)min.X);
            writer.WriteF32((float)min.Y);
            writer.WriteF32((float)min.Z);
            writer.WriteF32((float)max.X);
            writer.WriteF32((float)max.Y);
            writer.WriteF32((float)max.Z);
            foreach (MeshSubmesh submesh in submeshes)
            {
                writer.WriteU32((uint)submesh.FirstIndex);
                writer.WriteU32((uint)submesh.IndexCount);
                writer.WriteU8((byte)((submesh.Textured ? 1 : 0) | (submesh.DoubleSided ? 2 : 0)));
                writer.WriteF32(submesh.AlphaCutoff);
                writer.WriteString(submesh.Material);
            }
            foreach (Aabb box in solids)
            {
                writer.WriteF32((float)box.Min.X);
                writer.WriteF32((float)box.Min.Y);
                writer.WriteF32((float)box.Min.Z);
                writer.WriteF32((float)box.Max.X);
                writer.WriteF32((float)box.Max.Y);
                writer.WriteF32((float)box.Max.Z);
            }
            // Every target platform is little endian, as the cooked layout.
            writer.WriteBytes(MemoryMarshal.AsBytes<MeshVertex>(vertices));
            writer.WriteBytes(MemoryMarshal.AsBytes<uint>(indices));
            writer.WriteBytes(texture);
            return writer.ToArray();
        }
    }
}
