using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using RedStrata.Assets.Pipeline.Cooking;
using RedStrata.Assets.Pipeline.Processors;
using RedStrata.Core.Mathematics;
using RedStrata.Core.Serialization;
using RedStrata.Core.Jobs;
using RedStrata.Testing;

namespace RedStrata.Assets.Tests;

public sealed class AssetsGlbTests
{
    private static Double3 Position(MeshAsset mesh, int corner)
    {
        MeshVertex v = mesh.Vertices[(int)mesh.Indices[corner]];
        return new Double3(v.X, v.Y, v.Z);
    }

    private static Double3 Normal(MeshAsset mesh, int corner)
    {
        MeshVertex v = mesh.Vertices[(int)mesh.Indices[corner]];
        return new Double3(v.NormalX, v.NormalY, v.NormalZ) * (1.0 / 127);
    }

    private static void Near(Double3 expected, Double3 actual, double tolerance = 0.01)
    {
        Assert.Near(expected.X, actual.X, tolerance);
        Assert.Near(expected.Y, actual.Y, tolerance);
        Assert.Near(expected.Z, actual.Z, tolerance);
    }

    /// <summary>The geometric front face of the first triangle agrees with its stored normals.</summary>
    private static void AssertWinding(MeshAsset mesh)
    {
        Double3 a = Position(mesh, 0);
        Assert.True(Double3.Dot(Double3.Cross(Position(mesh, 1) - a, Position(mesh, 2) - a), Normal(mesh, 0)) > 0, "winding");
    }

    [Test]
    public void CooksATriangle()
    {
        MeshAsset mesh = GlbBuilder.Triangle().Load();

        Assert.Equal(3, mesh.Vertices.Length);
        Assert.Equal(3 * 28, mesh.VertexData.Length);
        Assert.SequenceEqual<uint>(new uint[] { 0, 1, 2 }, mesh.Indices.ToArray());
        Near(new Double3(0, 0, 0), mesh.Bounds.Min);
        Near(new Double3(1, 1, 0), mesh.Bounds.Max);
        Near(new Double3(0, 0, 1), Normal(mesh, 0));
        Assert.Equal(0xFFFFFFFFu, mesh.Vertices[0].Color);
        Assert.Equal(1, mesh.Submeshes.Length);
        Assert.Equal(new MeshSubmesh(0, 3, "", false), mesh.Submeshes[0]);
        Assert.Null(mesh.BaseColorTexture);
        AssertWinding(mesh);
    }

    [Test]
    public void VertexBytesFollowTheLayout()
    {
        var glb = new GlbBuilder();
        int position = glb.Floats("VEC3", 2, 3, 4, 3, 3, 4, 2, 4, 4);
        int uv = glb.Floats("VEC2", 1000.3f, 0.25f, 1, 0, 0, 1);
        glb.Mesh(GlbBuilder.Primitive(position, uv: uv, material: TextureMaterial(glb)));
        glb.Node(0);
        ReadOnlySpan<byte> data = glb.Load().VertexData;

        Assert.Equal(2f, BinaryPrimitives.ReadSingleLittleEndian(data));
        Assert.Equal(4f, BinaryPrimitives.ReadSingleLittleEndian(data[8..]));
        Assert.Equal((byte)127, data[14]);
        Assert.Equal((byte)0, data[15]);
        Assert.Equal(1000.3f, BinaryPrimitives.ReadSingleLittleEndian(data[16..]));
        Assert.Equal(0.25f, BinaryPrimitives.ReadSingleLittleEndian(data[20..]));
        Assert.Equal(0xFFFFFFFFu, BinaryPrimitives.ReadUInt32LittleEndian(data[24..]));
    }

    [Test]
    public void BakesNestedTransforms()
    {
        var glb = GlbBuilder.Triangle();
        glb.List("nodes").Clear();
        // The parent turns a quarter around Y and moves; the child scales and moves.
        double half = Math.Sqrt(0.5);
        glb.Node(translation: [10, 0, 0], rotation: [0, half, 0, half], children: [1]);
        glb.Node(0, translation: [0, 5, 0], scale: [2, 3, 1]);
        MeshAsset mesh = glb.Load();

        Near(new Double3(10, 5, 0), Position(mesh, 0));
        Near(new Double3(10, 5, -2), Position(mesh, 1));
        Near(new Double3(10, 8, 0), Position(mesh, 2));
        Near(new Double3(1, 0, 0), Normal(mesh, 0));
        AssertWinding(mesh);
    }

    [Test]
    public void MatrixNodesAndSceneRoots()
    {
        var glb = GlbBuilder.Triangle();
        glb.List("nodes").Clear();
        glb.Node(0, matrix: [1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 1, 2, 3, 1]);
        glb.Node(0, translation: [100, 0, 0]);
        glb.Add("scenes", new JsonObject { ["nodes"] = GlbBuilder.Numbers(1) });
        glb.Add("scenes", new JsonObject { ["nodes"] = GlbBuilder.Numbers(0) });
        glb.Root["scene"] = 1;
        MeshAsset mesh = glb.Load();

        Assert.Equal(3, mesh.Indices.Length);
        Near(new Double3(1, 2, 3), mesh.Bounds.Min);
        Near(new Double3(2, 3, 3), mesh.Bounds.Max);
    }

    [Test]
    public void NormalsFollowNonUniformScale()
    {
        var glb = new GlbBuilder();
        float h = (float)Math.Sqrt(0.5);
        int position = glb.Floats("VEC3", 1, 0, 0, 0, 1, 0, 0, 0, 1);
        int normal = glb.Floats("VEC3", h, h, 0, h, h, 0, h, h, 0);
        glb.Mesh(GlbBuilder.Primitive(position, normal));
        glb.Node(0, scale: [2, 1, 1]);

        Near(new Double3(1 / Math.Sqrt(5), 2 / Math.Sqrt(5), 0), Normal(glb.Load(), 0));
    }

    [Test]
    public void MirroredTransformFlipsWinding()
    {
        foreach (double[] scale in new[] { new double[] { -1, 1, 1 }, [1, 1, -1], [-1, -1, -1] })
        {
            MeshAsset mesh = GlbBuilder.Triangle(scale: scale).Load();
            Near(new Double3(0, 0, scale[2]), Normal(mesh, 0));
            Assert.SequenceEqual<uint>(new uint[] { 0, 2, 1 }, mesh.Indices.ToArray());
            AssertWinding(mesh);
        }
    }

    [Test]
    public void ComputesFlatNormals()
    {
        var glb = new GlbBuilder();
        // Two triangles of a bent quad sharing an edge; each gets its own vertices.
        int position = glb.Floats("VEC3", 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 1);
        glb.Mesh(GlbBuilder.Primitive(position, indices: glb.Bytes("SCALAR", 0, 1, 2, 0, 3, 1)));
        glb.Node(0);
        MeshAsset mesh = glb.Load();

        Assert.Equal(6, mesh.Vertices.Length);
        Near(new Double3(0, 0, 1), Normal(mesh, 0));
        Near(new Double3(0, 1, 0), Normal(mesh, 3));

        glb.List("nodes")[0]!["scale"] = GlbBuilder.Numbers(-1, 1, 1);
        MeshAsset mirrored = glb.Load();
        Near(new Double3(0, 0, 1), Normal(mirrored, 0));
        AssertWinding(mirrored);
    }

    [Test]
    public void ReadsInterleavedAndNormalizedData()
    {
        var glb = new GlbBuilder();
        var interleaved = new byte[3 * 16];
        float[] positions = [0, 0, 0, 1, 0, 0, 0, 1, 0];
        for (int i = 0; i < 3; i++)
        {
            for (int c = 0; c < 3; c++)
                BinaryPrimitives.WriteSingleLittleEndian(interleaved.AsSpan(i * 16 + 4 + c * 4), positions[i * 3 + c]);
        }
        int position = glb.Accessor(glb.View(interleaved, stride: 16), 5126, "VEC3", 3, offset: 4);
        int uv = glb.UShorts("VEC2", 65535, 0, 0, 65535, 0, 0);
        int color = glb.Bytes("VEC4", 255, 0, 0, 51, 0, 255, 0, 255, 0, 0, 255, 255);
        int material = TextureMaterial(glb, new JsonObject { ["alphaMode"] = "MASK" });
        glb.Mesh(GlbBuilder.Primitive(position, uv: uv, color: color, indices: glb.UInts(0, 1, 2), material: material));
        glb.Node(0);
        MeshAsset mesh = glb.Load();

        Near(new Double3(1, 0, 0), Position(mesh, 1));
        Assert.Equal(1f, mesh.Vertices[0].U);
        Assert.Equal(1f, mesh.Vertices[1].V);
        Assert.Equal(0x330000FFu, mesh.Vertices[0].Color);
        Assert.Equal(0xFF00FF00u, mesh.Vertices[1].Color);
    }

    [Test]
    public void BaseColorFactorIsMultipliedInLinearSpaceAndStoredAsSrgb()
    {
        var glb = new GlbBuilder();
        int position = glb.Floats("VEC3", 0, 0, 0, 1, 0, 0, 0, 1, 0);
        int color = glb.Floats("VEC3", 1, 1, 1, 1, 1, 1, 1, 1, 1);
        int material = glb.Add("materials", new JsonObject
        {
            ["name"] = "paint",
            ["pbrMetallicRoughness"] = new JsonObject { ["baseColorFactor"] = GlbBuilder.Numbers(0.5, 0, 1, 0.5) },
        });
        glb.Mesh(GlbBuilder.Primitive(position, color: color, material: material));
        glb.Node(0);
        MeshAsset mesh = glb.Load();

        // Linear 0.5 is 188 in sRGB; an opaque material has opaque vertices.
        Assert.Equal(0xFFFF00BCu, mesh.Vertices[0].Color);
        Assert.Equal("paint", mesh.Submeshes[0].Material);
    }

    private static GlbBuilder Textured(byte[]? png = null)
    {
        var glb = new GlbBuilder();
        int position = glb.Floats("VEC3", 0, 0, 0, 1, 0, 0, 0, 1, 0);
        int uv = glb.Floats("VEC2", 0, 0, 1, 0, 0, 1);
        int image = glb.Add("images", new JsonObject
        {
            ["mimeType"] = "image/png",
            ["bufferView"] = glb.View(png ?? AssetsTestTree.SmallPng()),
        });
        glb.Add("textures", new JsonObject { ["source"] = image });
        int skin = glb.Add("materials", new JsonObject
        {
            ["name"] = "skin",
            ["pbrMetallicRoughness"] = new JsonObject { ["baseColorTexture"] = new JsonObject { ["index"] = 0 } },
        });
        int plain = glb.Add("materials", new JsonObject { ["name"] = "plain" });
        glb.Mesh(
            GlbBuilder.Primitive(position, uv: uv, material: plain),
            GlbBuilder.Primitive(position, uv: uv, material: skin),
            GlbBuilder.Primitive(position, uv: uv, material: plain),
            GlbBuilder.Primitive(position));
        glb.Node(0);
        return glb;
    }

    [Test]
    public void GroupsSubmeshesByMaterialAndEmbedsTheTexture()
    {
        MeshAsset mesh = Textured().Load();

        Assert.SequenceEqual<MeshSubmesh>(
            new[]
            {
                new MeshSubmesh(0, 3, "", false),
                new MeshSubmesh(3, 3, "skin", true),
                new MeshSubmesh(6, 6, "plain", false),
            },
            mesh.Submeshes.ToArray());
        foreach (uint index in mesh.Indices) Assert.True(index < mesh.Vertices.Length);

        TextureData texture = mesh.BaseColorTexture!;
        Assert.Equal(2, texture.Width);
        Assert.Equal(2, texture.Height);
        Assert.Equal(1, texture.Layers);
        Assert.Equal(2, texture.MipCount);
        Assert.True(texture.IsSrgb);
    }

    [Test]
    public void UnusedMaterialsDoNotBringTheirTexture()
    {
        GlbBuilder glb = Textured();
        foreach (JsonNode? primitive in glb.List("meshes")[0]!["primitives"]!.AsArray()) primitive!.AsObject().Remove("material");
        Assert.Null(glb.Load().BaseColorTexture);
    }

    [Test]
    public void EqualInputGivesEqualBytes()
    {
        byte[] first = Textured().CookBytes();
        byte[] second = Textured().CookBytes();
        Assert.SequenceEqual<byte>(first, second);
    }

    [Test]
    public void CooksIntoAPakAndLoadsBySpan()
    {
        using var tree = new AssetsTestTree();
        tree.Write("src/models/box.glb", Textured().Build());
        using var jobs = new JobScheduler(2);
        string pak = Path.Combine(tree.Root, "game.rspak");
        Assert.Equal(0, AssetsTestTree.MakeCooker(null, PlatformProfile.Android, jobs).CookToPak(Path.Combine(tree.Root, "src"), pak).Failed);

        using AssetPack pack = AssetPack.Open(pak);
        MeshAsset mesh = pack.LoadMesh("models/box.glb");
        Assert.Equal(12, mesh.Indices.Length);
    }

    // -- Materials ------------------------------------------------------------------------------

    /// <summary>One triangle with a material; its vertex colours are float VEC4 with alpha 0.5.</summary>
    private static GlbBuilder Painted(JsonObject material)
    {
        var glb = new GlbBuilder();
        int position = glb.Floats("VEC3", 0, 0, 0, 1, 0, 0, 0, 1, 0);
        int color = glb.Floats("VEC4", 1, 1, 1, 0.5f, 1, 1, 1, 0.5f, 1, 1, 1, 0.5f);
        glb.Mesh(GlbBuilder.Primitive(position, color: color, material: glb.Add("materials", material)));
        glb.Node(0);
        return glb;
    }

    private static JsonObject Factor(double alpha) => new() { ["baseColorFactor"] = GlbBuilder.Numbers(1, 1, 1, alpha) };

    [Test]
    public void OpaqueMaterialsHaveOpaqueVertices()
    {
        foreach (string? mode in new[] { null, "OPAQUE" })
        {
            var material = new JsonObject { ["pbrMetallicRoughness"] = Factor(0), ["alphaCutoff"] = 0.9 };
            if (mode is not null) material["alphaMode"] = mode;
            MeshAsset mesh = Painted(material).Load();
            Assert.Equal(0xFFFFFFFFu, mesh.Vertices[0].Color);
            Assert.Equal(0f, mesh.Submeshes[0].AlphaCutoff);
        }
    }

    [Test]
    public void MaskKeepsAlphaAndCutoffAndBlendIsRefused()
    {
        MeshAsset mesh = Painted(new JsonObject { ["alphaMode"] = "MASK", ["pbrMetallicRoughness"] = Factor(0.5) }).Load();
        Assert.Equal(0x40FFFFFFu, mesh.Vertices[0].Color);
        Assert.Equal(0.5f, mesh.Submeshes[0].AlphaCutoff);
        Assert.Equal(0.25f, Painted(new JsonObject { ["alphaMode"] = "MASK", ["alphaCutoff"] = 0.25 }).Load().Submeshes[0].AlphaCutoff);

        Refused(Painted(new JsonObject { ["alphaMode"] = "BLEND" }).Build(), "BLEND is not supported");
        Refused(Painted(new JsonObject { ["alphaMode"] = "mask" }).Build(), "unknown alpha mode");
        Refused(Painted(new JsonObject { ["alphaMode"] = "MASK", ["alphaCutoff"] = -1 }).Build(), "alphaCutoff");
        Refused(Painted(new JsonObject { ["alphaMode"] = "MASK", ["alphaCutoff"] = 1e300 }).Build(), "alphaCutoff");
    }

    [Test]
    public void TextureAlphaIsKeptOnlyForMask()
    {
        // The small PNG is fully transparent.
        TextureData opaque = Textured().Load().BaseColorTexture!;
        for (int i = 3; i < opaque.Pixels.Length; i += 4) Assert.Equal((byte)255, opaque.Pixels[i]);

        GlbBuilder mask = Textured();
        mask.List("materials")[0]!["alphaMode"] = "MASK";
        TextureData kept = mask.Load().BaseColorTexture!;
        for (int i = 3; i < kept.Pixels.Length; i += 4) Assert.Equal((byte)0, kept.Pixels[i]);
    }

    [Test]
    public void DoubleSidedMaterialsMarkTheirSubmesh()
    {
        GlbBuilder glb = GlbBuilder.Triangle();
        FirstPrimitive(glb)["material"] = glb.Add("materials", new JsonObject { ["doubleSided"] = true });
        MeshAsset mesh = glb.Load();

        Assert.Equal(3, mesh.Vertices.Length);
        Assert.Equal(new MeshSubmesh(0, 3, "", false, 0, true), mesh.Submeshes[0]);
        AssertWinding(mesh);
        First(glb, "materials")["doubleSided"] = 1;
        Refused(glb.Build(), "boolean");
    }

    /// <summary>Adds a material with the small texture, and its sampler when one is given.</summary>
    private static int TextureMaterial(GlbBuilder glb, JsonObject? material = null, JsonObject? sampler = null)
    {
        int image = glb.Add("images", new JsonObject { ["bufferView"] = glb.View(AssetsTestTree.SmallPng()) });
        var texture = new JsonObject { ["source"] = image };
        if (sampler is not null) texture["sampler"] = glb.Add("samplers", sampler);
        material ??= new JsonObject();
        material["pbrMetallicRoughness"] = new JsonObject
        {
            ["baseColorTexture"] = new JsonObject { ["index"] = glb.Add("textures", texture) },
        };
        return glb.Add("materials", material);
    }

    [Test]
    public void LeftoverUvWithoutATextureIsNotRead()
    {
        foreach (bool withMaterial in new[] { false, true })
        {
            var glb = new GlbBuilder();
            int position = glb.Floats("VEC3", 0, 0, 0, 1, 0, 0, 0, 1, 0);
            // Too short and not finite: it would be refused if it were read.
            int uv = glb.Floats("VEC2", float.NaN, 5);
            int? material = withMaterial ? glb.Add("materials", new JsonObject()) : null;
            glb.Mesh(GlbBuilder.Primitive(position, uv: uv, material: material));
            glb.Node(0);
            foreach (MeshVertex v in glb.Load().Vertices)
            {
                Assert.Equal(0f, v.U);
                Assert.Equal(0f, v.V);
            }
        }
    }

    [Test]
    public void MaterialProblemsCountOnlyWhenPlaced()
    {
        static JsonObject Reference(int texCoord) => new()
        {
            ["baseColorTexture"] = new JsonObject { ["index"] = 0, ["texCoord"] = texCoord },
        };
        JsonObject[] bad =
        [
            new() { ["alphaMode"] = "BLEND" },
            new() { ["pbrMetallicRoughness"] = Reference(1) },
            new() { ["pbrMetallicRoughness"] = new JsonObject { ["baseColorTexture"] = new JsonObject { ["index"] = 1 } } },
        ];
        string[] reasons = ["BLEND", "first uv set", "KHR_texture_basisu"];
        for (int i = 0; i < bad.Length; i++)
        {
            GlbBuilder glb = Textured();
            glb.Add("textures", new JsonObject { ["extensions"] = new JsonObject { ["KHR_texture_basisu"] = new JsonObject() } });
            int material = glb.Add("materials", bad[i]);
            glb.Load(); // unused

            JsonObject primitive = FirstPrimitive(glb).DeepClone().AsObject();
            primitive["material"] = material;
            int hidden = glb.Node(glb.Mesh(primitive));
            int parent = glb.Node(scale: [0, 0, 0], children: [hidden]);
            glb.Root.Remove("buffers");
            glb.Load(); // placed only below a zero-scale node

            glb.List("nodes")[parent]!.AsObject().Remove("scale");
            glb.Root.Remove("buffers");
            Refused(glb.Build(), reasons[i]);
        }
    }

    [Test]
    public void OnlyRepeatMattersWhenTheUvLeavesTheTexture()
    {
        static GlbBuilder Wrapped(JsonObject sampler, params float[] uv)
        {
            var glb = new GlbBuilder();
            int position = glb.Floats("VEC3", 0, 0, 0, 1, 0, 0, 0, 1, 0);
            int texCoord = glb.Floats("VEC2", uv);
            glb.Mesh(GlbBuilder.Primitive(position, uv: texCoord, material: TextureMaterial(glb, sampler: sampler)));
            glb.Node(0);
            return glb;
        }

        float[] inside = [0, 0, 1, 0, 0, 1];
        float[] wideU = [0, 0, 2, 0, 0, 1];
        float[] wideV = [0, 0, 1, 0, 0, -1];
        Wrapped(new JsonObject(), 0, 0, 7, 0, 0, -3).Load();
        Wrapped(new JsonObject { ["wrapS"] = 10497, ["wrapT"] = 10497 }, 0, 0, 7, 0, 0, -3).Load();
        foreach (int mode in new[] { 33071, 33648 })
        {
            Wrapped(new JsonObject { ["wrapS"] = mode, ["wrapT"] = mode }, inside).Load();
            Refused(Wrapped(new JsonObject { ["wrapS"] = mode }, wideU).Build(), "only repeat");
            Refused(Wrapped(new JsonObject { ["wrapT"] = mode }, wideV).Build(), "only repeat");
            Wrapped(new JsonObject { ["wrapT"] = mode }, wideU).Load();
            Wrapped(new JsonObject { ["wrapS"] = mode }, wideV).Load();
        }
    }

    [Test]
    public void TransformsTextureCoordinates()
    {
        var transform = new JsonObject
        {
            ["offset"] = GlbBuilder.Numbers(0.25, 0.5),
            ["rotation"] = Math.PI / 2,
            ["scale"] = GlbBuilder.Numbers(2, 4),
            ["texCoord"] = 0,
        };
        GlbBuilder glb = Textured();
        JsonNode reference = glb.List("materials")[0]!["pbrMetallicRoughness"]!["baseColorTexture"]!;
        reference["texCoord"] = 1; // replaced by the extension
        reference["extensions"] = new JsonObject { ["KHR_texture_transform"] = transform };
        glb.Root["extensionsRequired"] = new JsonArray(JsonValue.Create("KHR_texture_transform"));

        MeshAsset mesh = glb.Load();
        MeshSubmesh skin = mesh.Submeshes[1];
        MeshVertex a = mesh.Vertices[(int)mesh.Indices[skin.FirstIndex]];
        MeshVertex b = mesh.Vertices[(int)mesh.Indices[skin.FirstIndex + 1]];
        MeshVertex c = mesh.Vertices[(int)mesh.Indices[skin.FirstIndex + 2]];
        // (0,0), (1,0), (0,1) become (0.25,0.5), (0.25,-1.5), (4.25,0.5).
        Assert.Near(0.25, a.U, 1e-5);
        Assert.Near(0.5, a.V, 1e-5);
        Assert.Near(0.25, b.U, 1e-5);
        Assert.Near(-1.5, b.V, 1e-5);
        Assert.Near(4.25, c.U, 1e-5);
        Assert.Near(0.5, c.V, 1e-5);

        transform["texCoord"] = 1;
        Refused(glb.Build(), "first uv set");
        transform.Remove("texCoord");
        Refused(glb.Build(), "first uv set");
    }

    [Test]
    public void KeepsTextureCoordinatesAsFloats()
    {
        var glb = new GlbBuilder();
        int position = glb.Floats("VEC3", 0, 0, 0, 1, 0, 0, 0, 1, 0);
        int uv = glb.Floats("VEC2", 1000.3f, -500.25f, 100_000.5f, 0, 0.70005f, 100.03f);
        glb.Mesh(GlbBuilder.Primitive(position, uv: uv, material: TextureMaterial(glb)));
        glb.Node(0);
        MeshAsset mesh = glb.Load();

        Assert.Equal(1000.3f, mesh.Vertices[0].U);
        Assert.Equal(-500.25f, mesh.Vertices[0].V);
        Assert.Equal(100_000.5f, mesh.Vertices[1].U);
        Assert.Equal(100.03f, mesh.Vertices[2].V);

        First(glb, "materials")["pbrMetallicRoughness"]!["baseColorTexture"]!["extensions"] = new JsonObject
        {
            ["KHR_texture_transform"] = new JsonObject { ["scale"] = GlbBuilder.Numbers(1e300, 1) },
        };
        Refused(glb.Build(), "not finite");
    }

    // -- Accessors and nodes --------------------------------------------------------------------

    [Test]
    public void MatrixColumnsAreRespected()
    {
        // A quarter turn around Z after scaling X by 2 and Y by 3; then moved.
        GlbBuilder glb = GlbBuilder.Triangle();
        First(glb, "nodes")["matrix"] = GlbBuilder.Numbers(0, 2, 0, 0, -3, 0, 0, 0, 0, 0, 1, 0, 10, 20, 30, 1);
        MeshAsset mesh = glb.Load();

        Near(new Double3(10, 20, 30), Position(mesh, 0));
        Near(new Double3(10, 22, 30), Position(mesh, 1));
        Near(new Double3(7, 20, 30), Position(mesh, 2));
        Near(new Double3(0, 0, 1), Normal(mesh, 0));
        AssertWinding(mesh);
    }

    [Test]
    public void ReadsUShortAndFloatColorsWithAlpha()
    {
        foreach (bool isFloat in new[] { false, true })
        {
            var glb = new GlbBuilder();
            int position = glb.Floats("VEC3", 0, 0, 0, 1, 0, 0, 0, 1, 0);
            int color = isFloat
                ? glb.Floats("VEC4", 1, 0, 0, 0.2f, 0, 1, 0, 1, 0, 0, 1, 1)
                : glb.UShorts("VEC4", 65535, 0, 0, 13107, 0, 65535, 0, 65535, 0, 0, 65535, 65535);
            int material = glb.Add("materials", new JsonObject { ["alphaMode"] = "MASK" });
            glb.Mesh(GlbBuilder.Primitive(position, color: color, material: material));
            glb.Node(0);
            MeshAsset mesh = glb.Load();

            Assert.Equal(0x330000FFu, mesh.Vertices[0].Color);
            Assert.Equal(0xFF00FF00u, mesh.Vertices[1].Color);
            Assert.Equal(0xFFFF0000u, mesh.Vertices[2].Color);
        }
    }

    [Test]
    public void ReadsAttributesInterleavedInOneView()
    {
        float[] data =
        [
            0, 0, 0, 0, 0, 1, 0, 0,
            1, 0, 0, 0, 0, 1, 1, 0,
            0, 1, 0, 0, 0, 1, 0, 1,
        ];
        var glb = new GlbBuilder();
        int view = glb.View(MemoryMarshal.AsBytes(data.AsSpan()).ToArray(), stride: 32);
        glb.Mesh(GlbBuilder.Primitive(
            glb.Accessor(view, 5126, "VEC3", 3),
            glb.Accessor(view, 5126, "VEC3", 3, offset: 12),
            glb.Accessor(view, 5126, "VEC2", 3, offset: 24),
            material: TextureMaterial(glb)));
        glb.Node(0);
        MeshAsset mesh = glb.Load();

        Near(new Double3(0, 1, 0), Position(mesh, 2));
        Near(new Double3(0, 0, 1), Normal(mesh, 2));
        Assert.Equal(1f, mesh.Vertices[1].U);
        Assert.Equal(1f, mesh.Vertices[2].V);
    }

    [Test]
    public void CopiesOnlyUsedVerticesOfSharedBuffers()
    {
        var glb = new GlbBuilder();
        var points = new float[30];
        for (int i = 0; i < 10; i++) points[i * 3] = i;
        points[7 * 3 + 1] = 1;
        int position = glb.Floats("VEC3", points);
        int indices = glb.UShorts("SCALAR", 7, 2, 5);
        glb.Mesh(
            GlbBuilder.Primitive(position, indices: indices),
            GlbBuilder.Primitive(position, indices: glb.UShorts("SCALAR", 5, 7, 2)));
        glb.Node(0);
        MeshAsset flat = glb.Load();
        Assert.Equal(6, flat.Vertices.Length);
        Near(new Double3(2, 0, 0), flat.Bounds.Min);
        Near(new Double3(7, 1, 0), flat.Bounds.Max);

        glb.Root.Remove("buffers");
        int normal = glb.Floats("VEC3", Repeat(10, 0, 0, 1));
        foreach (JsonNode? primitive in glb.List("meshes")[0]!["primitives"]!.AsArray()) primitive!["attributes"]!["NORMAL"] = normal;
        MeshAsset mesh = glb.Load();
        Assert.Equal(6, mesh.Vertices.Length);
        // First use order: 7, 2, 5 and then 5, 7, 2.
        Assert.Equal(7f, mesh.Vertices[0].X);
        Assert.Equal(2f, mesh.Vertices[1].X);
        Assert.Equal(5f, mesh.Vertices[2].X);
        Assert.Equal(5f, mesh.Vertices[3].X);
        Assert.SequenceEqual<uint>(new uint[] { 0, 1, 2, 3, 4, 5 }, mesh.Indices.ToArray());
    }

    private static float[] Repeat(int count, params float[] value)
    {
        var result = new float[count * value.Length];
        for (int i = 0; i < result.Length; i++) result[i] = value[i % value.Length];
        return result;
    }

    [Test]
    public void ResolvesSharedDataOnceHoweverOftenItIsUsed()
    {
        GlbBuilder glb = GlbBuilder.Triangle();
        // A padded accessor is expensive to search, so it must not be searched for every use.
        JsonObject position = First(glb, "accessors");
        for (int i = 0; i < 20_000; i++) position["pad" + i] = 0;
        JsonObject second = FirstPrimitive(glb).DeepClone().AsObject();
        glb.List("meshes")[0]!["primitives"]!.AsArray().Add((JsonNode)second);
        glb.Mesh(FirstPrimitive(glb).DeepClone().AsObject());
        for (int i = 0; i < 200; i++) glb.Node(i % 2);

        var work = new GlbProcessor.GlbWork();
        byte[] cooked = new GlbProcessor().Process(
            new ProcessContext("source", GlbBuilder.Path, glb.Build(), PlatformProfile.Desktop), work);

        Assert.Equal(3, work.AccessorReads);
        Assert.Equal(3, work.ViewReads);
        Assert.Equal(9L, work.IndicesRead); // three distinct primitives
        MeshAsset mesh = new MeshLoader().Parse(cooked, null!);
        Assert.Equal(work.VerticesDecoded, (long)mesh.Vertices.Length);
    }

    [Test]
    public void ZeroScaleHidesANodeAndItsChildren()
    {
        GlbBuilder glb = GlbBuilder.Triangle(translation: [5, 0, 0]);
        glb.Node(0, scale: [0, 0, 0], children: [2]);
        glb.Node(0);
        MeshAsset mesh = glb.Load();
        Assert.Equal(3, mesh.Indices.Length);
        Near(new Double3(5, 0, 0), mesh.Bounds.Min);

        Refused(GlbBuilder.Triangle(scale: [0, 0, 0]).Build(), "no triangles");
        Refused(GlbBuilder.Triangle(scale: [0, 0, 1]).Build(), "singular");
    }

    [Test]
    public void ErrorsNameTheElement()
    {
        var glb = new GlbBuilder();
        glb.Mesh(GlbBuilder.Primitive(glb.Floats("VEC3", float.NaN, 0, 0, 1, 0, 0, 0, 1, 0)));
        glb.Node(0);
        First(glb, "nodes")["name"] = "Arm\r\n\u0007" + new string('x', 500);
        First(glb, "meshes")["name"] = "Box";
        Refused(glb.Build(), "node 0 'Arm" + new string('x', 61) + "', mesh 0 'Box', primitive 0, accessor 0: ");

        RefusedAfter(g => First(g, "materials")["alphaMode"] = "BLEND", "material 0 'skin': ");
        RefusedAfter(g => First(g, "accessors")["count"] = 4, "accessor 0: ");
        RefusedAfter(g => g.Root["extensionsRequired"] = new JsonArray(JsonValue.Create("A\nB")), "'AB'");
    }

    [Test]
    public void SaysHowToFixUnsupportedImages()
    {
        RefusedAfter(g => First(g, "images")["mimeType"] = "image/jpeg", "JPEG; only PNG is supported, export the texture as PNG");

        GlbBuilder unnamed = Textured([0xFF, 0xD8, 0xFF, 0xE0, 0, 0]);
        First(unnamed, "images").Remove("mimeType");
        Refused(unnamed.Build(), "export the texture as PNG");

        RefusedAfter(g =>
        {
            g.List("textures")[0] = new JsonObject
            {
                ["extensions"] = new JsonObject { ["KHR_texture_basisu"] = new JsonObject { ["source"] = 0 } },
            };
        }, "extension 'KHR_texture_basisu'");
    }

    // -- Refusals -------------------------------------------------------------------------------

    private static void Refused(byte[] glb, string reason)
    {
        var ex = Assert.Throws<AssetProcessException>(() => GlbBuilder.Cook(glb));
        Assert.Equal(GlbBuilder.Path, ex.AssetPath);
        Assert.True(ex.Message.StartsWith(GlbBuilder.Path + ": ", StringComparison.Ordinal), ex.Message);
        Assert.True(ex.Message.Contains(reason, StringComparison.OrdinalIgnoreCase), $"'{reason}' not in: {ex.Message}");
    }

    private static void RefusedAfter(Action<GlbBuilder> change, string reason)
    {
        GlbBuilder glb = Textured();
        change(glb);
        Refused(glb.Build(), reason);
    }

    private static JsonObject FirstPrimitive(GlbBuilder glb) => glb.List("meshes")[0]!["primitives"]![0]!.AsObject();

    private static JsonObject First(GlbBuilder glb, string list) => glb.List(list)[0]!.AsObject();

    [Test]
    public void RefusesUnsupportedFeatures()
    {
        RefusedAfter(g => g.Add("skins", new JsonObject()), "skins");
        RefusedAfter(g => First(g, "nodes")["skin"] = 0, "skins");
        RefusedAfter(g => g.Add("animations", new JsonObject()), "animations");
        RefusedAfter(g => FirstPrimitive(g)["targets"] = new JsonArray(), "morph targets");
        RefusedAfter(g => First(g, "meshes")["weights"] = GlbBuilder.Numbers(1), "morph targets");
        RefusedAfter(g => First(g, "nodes")["weights"] = GlbBuilder.Numbers(1), "morph targets");
        RefusedAfter(g => g.Root["extensionsRequired"] = new JsonArray(JsonValue.Create("KHR_draco_mesh_compression")), "KHR_draco");
        RefusedAfter(g => g.Add("buffers", new JsonObject { ["byteLength"] = 4, ["uri"] = "a.bin" }), "external buffers");
        RefusedAfter(g => First(g, "images")["uri"] = "a.png", "URI");
        RefusedAfter(g => First(g, "accessors")["sparse"] = new JsonObject(), "sparse");
        foreach (int mode in new[] { 0, 1, 2, 3, 5, 6 })
            RefusedAfter(g => FirstPrimitive(g)["mode"] = mode, "primitive mode");
        RefusedAfter(g => First(g, "materials")["pbrMetallicRoughness"]!["baseColorTexture"]!["texCoord"] = 1, "first uv set");
        RefusedAfter(g =>
        {
            g.Add("images", new JsonObject { ["bufferView"] = 0 });
            g.Add("textures", new JsonObject { ["source"] = 1 });
            g.List("materials")[1]!["pbrMetallicRoughness"] =
                new JsonObject { ["baseColorTexture"] = new JsonObject { ["index"] = 1 } };
        }, "only one texture");

        GlbBuilder optional = Textured();
        optional.Root["extensionsUsed"] = new JsonArray(JsonValue.Create("KHR_materials_unlit"));
        optional.Load();
    }

    [Test]
    public void RefusesBadData()
    {
        RefusedAfter(g => First(g, "bufferViews")["byteLength"] = 100_000, "exceeds the buffer");
        RefusedAfter(g => First(g, "bufferViews")["byteOffset"] = int.MaxValue, "exceeds the buffer");
        RefusedAfter(g => First(g, "bufferViews")["byteStride"] = 4, "stride");
        RefusedAfter(g => First(g, "accessors")["count"] = 4, "exceeds its buffer view");
        RefusedAfter(g => First(g, "accessors")["count"] = 4_000_001, "'count'");
        RefusedAfter(g => First(g, "accessors")["count"] = -1, "'count'");
        RefusedAfter(g => First(g, "accessors")["count"] = 1e300, "'count'");
        RefusedAfter(g => First(g, "accessors")["byteOffset"] = int.MaxValue, "exceeds its buffer view");
        RefusedAfter(g => First(g, "accessors").Remove("bufferView"), "without a buffer view");
        RefusedAfter(g => First(g, "accessors")["componentType"] = 5123, "POSITION");
        RefusedAfter(g => g.Add("buffers", new JsonObject { ["byteLength"] = 100_000 }), "longer than the binary chunk");
        RefusedAfter(g => FirstPrimitive(g)["indices"] = 99, "indices");
        RefusedAfter(g => FirstPrimitive(g)["indices"] = g.UShorts("SCALAR", 0, 1, 3), "outside the vertices");
        RefusedAfter(g => FirstPrimitive(g)["indices"] = g.UShorts("SCALAR", 0, 1), "multiple of three");
        RefusedAfter(g => FirstPrimitive(g)["attributes"]!["NORMAL"] = g.Floats("VEC3", 0, 0, 1), "different counts");
        RefusedAfter(g => FirstPrimitive(g)["attributes"]!.AsObject().Remove("POSITION"), "POSITION");
        RefusedAfter(g => g.List("meshes")[0]!["primitives"]![1]!["attributes"]!.AsObject().Remove("TEXCOORD_0"), "TEXCOORD_0");
    }

    [Test]
    public void RefusesNonFiniteValuesAndBadTransforms()
    {
        foreach (float bad in new[] { float.NaN, float.PositiveInfinity, float.NegativeInfinity })
        {
            var glb = new GlbBuilder();
            glb.Mesh(GlbBuilder.Primitive(glb.Floats("VEC3", bad, 0, 0, 1, 0, 0, 0, 1, 0)));
            glb.Node(0);
            Refused(glb.Build(), "not finite");

            GlbBuilder normal = GlbBuilder.Triangle();
            FirstPrimitive(normal)["attributes"]!["NORMAL"] = normal.Floats("VEC3", 0, 0, bad, 0, 0, 1, 0, 0, 1);
            Refused(normal.Build(), "not finite");
        }

        Refused(GlbBuilder.Triangle(scale: [1e200, 1e200, 1e200]).Build(), "not finite");
        Refused(GlbBuilder.Triangle(translation: [1e200, 0, 0]).Build(), "not finite");
        Refused(GlbBuilder.Triangle(scale: [1, 0, 1]).Build(), "singular");
        Refused(GlbBuilder.Triangle(rotation: [0, 0, 0, 0]).Build(), "quaternion");
        Refused(GlbBuilder.Triangle(translation: [1, 2]).Build(), "needs 3 numbers");

        GlbBuilder matrix = GlbBuilder.Triangle();
        First(matrix, "nodes")["matrix"] = GlbBuilder.Numbers(1, 0, 0, 1, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1);
        Refused(matrix.Build(), "not affine");
    }

    [Test]
    public void BoundsTheNodeHierarchy()
    {
        static GlbBuilder Chain(int length)
        {
            GlbBuilder glb = GlbBuilder.Triangle();
            glb.List("nodes").Clear();
            for (int i = 0; i < length - 1; i++) glb.Node(children: [i + 1]);
            glb.Node(0);
            return glb;
        }

        Chain(64).Load();
        Refused(Chain(65).Build(), "deeper");

        GlbBuilder cycle = Chain(3);
        cycle.List("nodes")[2]!["children"] = GlbBuilder.Numbers(0);
        Refused(cycle.Build(), "cycle");

        GlbBuilder self = Chain(1);
        First(self, "nodes")["children"] = GlbBuilder.Numbers(0);
        Refused(self.Build(), "cycle");

        GlbBuilder shared = Chain(2);
        shared.Node(children: [1]);
        Refused(shared.Build(), "two parents");

        GlbBuilder many = Chain(1);
        for (int i = 0; i < 10_000; i++) many.Node();
        Refused(many.Build(), "limit is 10000");

        GlbBuilder childRoot = Chain(2);
        childRoot.Add("scenes", new JsonObject { ["nodes"] = GlbBuilder.Numbers(1) });
        Refused(childRoot.Build(), "child node");

        GlbBuilder empty = Chain(1);
        First(empty, "nodes").Remove("mesh");
        Refused(empty.Build(), "no triangles");
    }

    [Test]
    public void LimitsTotalsAcrossInstances()
    {
        static GlbBuilder Instances(int vertices, int indices, int nodes)
        {
            var glb = new GlbBuilder();
            int position = glb.Floats("VEC3", new float[vertices * 3]);
            int normal = glb.Floats("VEC3", new float[vertices * 3]);
            var corners = new uint[indices];
            for (int i = 0; i < indices; i++) corners[i] = (uint)(i % vertices);
            glb.Mesh(GlbBuilder.Primitive(position, normal, indices: glb.UInts(corners)));
            for (int i = 0; i < nodes; i++) glb.Node(0);
            return glb;
        }

        Refused(Instances(100_002, 100_002, 10).Build(), "vertices");
        Refused(Instances(3, 600_000, 7).Build(), "indices");

        // Without normals every index becomes a vertex.
        GlbBuilder flat = Instances(3, 500_001, 2);
        FirstPrimitive(flat)["attributes"]!.AsObject().Remove("NORMAL");
        Refused(flat.Build(), "vertices");
    }

    [Test]
    public void RefusesBadContainers()
    {
        byte[] good = GlbBuilder.Triangle().Build();
        Refused([], "not a glTF binary");
        Refused(Encoding.UTF8.GetBytes("{\"asset\":{\"version\":\"2.0\"}}"), "not a glTF binary");

        byte[] version = (byte[])good.Clone();
        version[4] = 1;
        Refused(version, "version 1");

        byte[] chunk = (byte[])good.Clone();
        BinaryPrimitives.WriteUInt32LittleEndian(chunk.AsSpan(12), uint.MaxValue);
        Refused(chunk, "exceeds the file");

        Refused(GlbBuilder.Container("{", []), "invalid glTF JSON");
        Refused(GlbBuilder.Container("[]", []), "must be an object");
        Refused(GlbBuilder.Container("{\"asset\":{\"version\":\"1.0\"}}", []), "2.0");
        Refused(GlbBuilder.Container("{\"asset\":{\"version\":\"\\ud800\"}}", []), "invalid glTF JSON");
        Refused(GlbBuilder.Container(new string('[', 100) + new string(']', 100), []), "invalid glTF JSON");
    }

    // -- Damaged input --------------------------------------------------------------------------

    [Test]
    public void EveryTruncatedPrefixIsRefused()
    {
        byte[] good = Textured().Build();
        for (int length = 0; length < good.Length; length++)
        {
            byte[] cut = good[..length];
            Assert.Throws<AssetProcessException>(() => GlbBuilder.Cook(cut));

            // Also with a length field that matches, so the check behind it is reached.
            if (length >= 12)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(cut.AsSpan(8), (uint)length);
                Assert.Throws<AssetProcessException>(() => GlbBuilder.Cook(cut));
            }
        }
    }

    [Test]
    public void RandomByteChangesOnlyGiveTheDefinedError()
    {
        byte[] good = Textured().Build();
        var random = new Random(12345);
        int refused = 0;
        for (int round = 0; round < 6000; round++)
        {
            byte[] damaged = Damage(good, random);
            long before = GC.GetAllocatedBytesForCurrentThread();
            try
            {
                new MeshLoader().Parse(GlbBuilder.Cook(damaged), null!);
            }
            catch (AssetProcessException)
            {
                refused++;
            }
            Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 16 << 20, $"allocation in round {round}");
        }
        Assert.True(refused > 1000, $"only {refused} refused");
    }

    private static byte[] Damage(byte[] good, Random random)
    {
        byte[] damaged = (byte[])good.Clone();
        int changes = random.Next(1, 5);
        for (int i = 0; i < changes; i++)
        {
            int at = random.Next(damaged.Length);
            // Digits keep the JSON well formed more often, which reaches the deeper checks.
            damaged[at] = damaged[at] is >= (byte)'0' and <= (byte)'9' && random.Next(2) == 0
                ? (byte)('0' + random.Next(10))
                : (byte)random.Next(256);
        }
        return damaged;
    }

    [Test]
    public void DamagedCookedMeshOnlyThrowsWireFormat()
    {
        byte[] good = Textured().CookBytes();
        var loader = new MeshLoader();
        for (int length = 0; length < good.Length; length++)
        {
            byte[] cut = good[..length];
            Assert.Throws<WireFormatException>(() => loader.Parse(cut, null!));
        }
        Assert.Throws<WireFormatException>(() => loader.Parse([.. good, 0], null!));

        var random = new Random(777);
        for (int round = 0; round < 6000; round++)
        {
            byte[] damaged = Damage(good, random);
            long before = GC.GetAllocatedBytesForCurrentThread();
            try
            {
                loader.Parse(damaged, null!);
            }
            catch (WireFormatException)
            {
            }
            Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 1 << 20, $"allocation in round {round}");
        }
    }

    [Test]
    public void CookedMeshChecksItsCountsAndContent()
    {
        byte[] good = GlbBuilder.Triangle().CookBytes();
        const int Submesh = 48, Vertices = Submesh + 14, Indices = Vertices + 3 * 28;
        Assert.Equal(Indices + 12, good.Length);

        void Bad(int offset, uint value)
        {
            byte[] damaged = (byte[])good.Clone();
            BinaryPrimitives.WriteUInt32LittleEndian(damaged.AsSpan(offset), value);
            Assert.Throws<WireFormatException>(() => new MeshLoader().Parse(damaged, null!));
        }

        Bad(0, 2);                                            // version
        foreach (int count in new[] { 4, 8, 12, 16, 20 }) Bad(count, uint.MaxValue);
        Bad(4, MeshAsset.MaxVertices);
        Bad(8, MeshAsset.MaxIndices - 1);
        Bad(24, 0x7FC00000);                                  // NaN bounds
        Bad(36, BitConverter.SingleToUInt32Bits(2));          // wrong bounds
        Bad(Submesh, 3);                                      // first index
        Bad(Submesh + 4, 6);                                  // index count
        Bad(Submesh + 9, BitConverter.SingleToUInt32Bits(-1));          // negative cutoff
        Bad(Submesh + 9, BitConverter.SingleToUInt32Bits(float.NaN));   // NaN cutoff
        Bad(Vertices, BitConverter.SingleToUInt32Bits(float.NaN));
        Bad(Vertices + 12, 0x017F0000);                       // reserved byte
        Bad(Indices, 3);                                      // index outside the vertices
        Bad(Vertices + 16, BitConverter.SingleToUInt32Bits(float.NaN));             // u
        Bad(Vertices + 20, BitConverter.SingleToUInt32Bits(float.PositiveInfinity)); // v

        foreach (byte flags in new byte[] { 1, 4, 8, 128, 255 })   // textured without a texture, unknown bits
        {
            byte[] damaged = (byte[])good.Clone();
            damaged[Submesh + 8] = flags;
            Assert.Throws<WireFormatException>(() => new MeshLoader().Parse(damaged, null!));
        }
        byte[] doubleSided = (byte[])good.Clone();
        doubleSided[Submesh + 8] = 2;
        Assert.True(((MeshAsset)new MeshLoader().Parse(doubleSided, null!)).Submeshes[0].DoubleSided);
    }

    // -- Solids ----------------------------------------------------------------------------------

    /// <summary>A cube from 0 to 1: corner n is at the upper end of x, y, z for its bits 0, 1, 2.</summary>
    private static readonly ushort[] CubeTriangles =
    [
        0, 2, 6, 0, 6, 4, 1, 5, 7, 1, 7, 3, 0, 4, 5, 0, 5, 1,
        2, 3, 7, 2, 7, 6, 0, 1, 3, 0, 3, 2, 4, 6, 7, 4, 7, 5,
    ];

    private static float[] CubeCorners()
    {
        var corners = new float[24];
        for (int i = 0; i < 24; i++) corners[i] = (i / 3 >> (i % 3)) & 1;
        return corners;
    }

    private static int Cube(GlbBuilder glb, float[]? corners = null, ushort[]? triangles = null)
    {
        int position = glb.Floats("VEC3", corners ?? CubeCorners());
        int indices = glb.UShorts("SCALAR", triangles ?? CubeTriangles);
        return glb.Mesh(GlbBuilder.Primitive(position, indices: indices));
    }

    private static int Named(GlbBuilder glb, int node, string name)
    {
        glb.List("nodes")[node]!["name"] = name;
        return node;
    }

    private static GlbBuilder WithSolid(double[]? translation = null, double[]? rotation = null, double[]? scale = null,
        float[]? corners = null, ushort[]? triangles = null)
    {
        GlbBuilder glb = GlbBuilder.Triangle();
        glb.Root.Remove("buffers");
        Named(glb, glb.Node(Cube(glb, corners, triangles), translation, rotation, scale), "solid:box");
        return glb;
    }

    private static void AssertBox(Aabb box, double x0, double y0, double z0, double x1, double y1, double z1)
    {
        Assert.Near(x0, box.Min.X, 1e-5);
        Assert.Near(y0, box.Min.Y, 1e-5);
        Assert.Near(z0, box.Min.Z, 1e-5);
        Assert.Near(x1, box.Max.X, 1e-5);
        Assert.Near(y1, box.Max.Y, 1e-5);
        Assert.Near(z1, box.Max.Z, 1e-5);
    }

    [Test]
    public void SolidNodesGiveBoxesAndAreNotDrawn()
    {
        Assert.Equal(0, GlbBuilder.Triangle().Load().Solids.Length);

        // A quarter turn about Y takes +X to -Z and +Z to +X.
        double half = Math.Sqrt(0.5);
        MeshAsset mesh = WithSolid([10, 2, 3], [0, half, 0, half], [2, 3, 4]).Load();
        Assert.Equal(3, mesh.Vertices.Length);
        Assert.Equal(3, mesh.Indices.Length);
        Assert.Equal(1, mesh.Submeshes.Length);
        Assert.Equal(1, mesh.Solids.Length);
        AssertBox(mesh.Solids[0], 10, 2, 1, 14, 5, 3);
        Assert.True(mesh.Bounds.Max.X <= 1, "solids are not part of the bounds");

        Assert.True(WithSolid([1, 2, 3]).CookBytes().AsSpan().SequenceEqual(WithSolid([1, 2, 3]).CookBytes()), "equal bytes");
    }

    [Test]
    public void SolidBoxesFollowAMirroredParent()
    {
        GlbBuilder glb = GlbBuilder.Triangle();
        glb.Root.Remove("buffers");
        int box = Named(glb, glb.Node(Cube(glb), translation: [2, 0, 0], scale: [1, 2, 1]), "solid:wall");
        glb.Node(translation: [1, 0, 0], scale: [-1, 1, 1], children: [box]);
        MeshAsset mesh = glb.Load();

        Assert.Equal(1, mesh.Solids.Length);
        AssertBox(mesh.Solids[0], -2, 0, 0, -1, 2, 1);
    }

    [Test]
    public void SolidMeshesNeedOnlyPositions()
    {
        // Not indexed, in two primitives, with a material that could not be drawn and leftovers that are not read.
        var glb = GlbBuilder.Triangle();
        glb.Root.Remove("buffers");
        float[] corners = CubeCorners();
        int blend = glb.Add("materials", new JsonObject { ["alphaMode"] = "BLEND" });
        var primitives = new JsonObject[2];
        for (int half = 0; half < 2; half++)
        {
            var positions = new List<float>();
            foreach (ushort corner in CubeTriangles.AsSpan(half * 18, 18))
                positions.AddRange(corners.AsSpan(corner * 3, 3).ToArray());
            int position = glb.Floats("VEC3", positions.ToArray());
            primitives[half] = GlbBuilder.Primitive(position, uv: glb.Floats("VEC2", float.NaN, 0), material: blend);
        }
        Named(glb, glb.Node(glb.Mesh(primitives)), "solid:");
        MeshAsset mesh = glb.Load();

        Assert.Equal(3, mesh.Vertices.Length);
        AssertBox(mesh.Solids[0], 0, 0, 0, 1, 1, 1);
    }

    [Test]
    public void OnlyTheExactNameAndOnlyShownNodesAreSolids()
    {
        GlbBuilder glb = WithSolid();
        glb.List("nodes")[1]!["name"] = "Solid:box";
        MeshAsset drawn = glb.Load();
        Assert.Equal(0, drawn.Solids.Length);
        Assert.Equal(39, drawn.Indices.Length);

        Assert.Equal(0, WithSolid(scale: [0, 0, 0]).Load().Solids.Length);
        Refused(WithSolid(scale: [1, 0, 1]).Build(), "singular");

        // Children of a solid node follow their own names.
        GlbBuilder tree = GlbBuilder.Triangle();
        Named(tree, 0, "solid:group");
        tree.Root.Remove("buffers");
        int child = tree.Node(Cube(tree));
        tree.List("nodes")[0]!.AsObject().Remove("mesh");
        tree.List("nodes")[0]!["children"] = new JsonArray(child);
        tree.List("scenes").Clear();
        tree.Root.Remove("scenes");
        tree.Root.Remove("scene");
        Assert.Equal(36, tree.Load().Indices.Length);
    }

    [Test]
    public void RefusesAFileWithOnlySolids()
    {
        var glb = new GlbBuilder();
        Named(glb, glb.Node(Cube(glb)), "solid:box");
        Refused(glb.Build(), "no triangles to draw");
    }

    [Test]
    public void RefusesSolidMeshesThatAreNotBoxes()
    {
        double eighth = Math.PI / 8;
        Refused(WithSolid(rotation: [0, Math.Sin(eighth), 0, Math.Cos(eighth)]).Build(), "not at a corner");

        float[] slanted = CubeCorners();
        slanted[7 * 3] = 0.75f;
        Refused(WithSolid(corners: slanted).Build(), "node 1 'solid:box'");

        Refused(WithSolid(triangles: CubeTriangles[..30]).Build(), "side is open");
        // The same half of a face twice does not close it.
        ushort[] doubled = (ushort[])CubeTriangles.Clone();
        CubeTriangles.AsSpan(0, 3).CopyTo(doubled.AsSpan(3));
        Refused(WithSolid(triangles: doubled).Build(), "side is open");
        Refused(WithSolid(triangles: [.. CubeTriangles, 0, 1, 7]).Build(), "through its inside");
        Refused(WithSolid(scale: [1, 0.001, 1]).Build(), "flat");

        var many = new List<ushort>();
        for (int i = 0; i < 11; i++) many.AddRange(CubeTriangles);
        Refused(WithSolid(triangles: many.ToArray()).Build(), "more than 128 triangles");

        Refused(WithSolid(triangles: [0, 1, 8]).Build(), "outside the vertices");
        float[] broken = CubeCorners();
        broken[0] = float.NaN;
        Refused(WithSolid(corners: broken).Build(), "not finite");

        // Rounding of an exporter and extra triangles without area are accepted.
        float[] rough = CubeCorners();
        rough[0] = 0.0004f;
        WithSolid(corners: rough, triangles: [.. CubeTriangles, 0, 0, 1]).Load();
    }

    [Test]
    public void LimitsTheNumberOfSolids()
    {
        static GlbBuilder Boxes(int count)
        {
            GlbBuilder glb = GlbBuilder.Triangle();
            glb.Root.Remove("buffers");
            int cube = Cube(glb);
            for (int i = 0; i < count; i++) Named(glb, glb.Node(cube, translation: [i * 2, 0, 0]), "solid:" + i);
            return glb;
        }

        MeshAsset mesh = Boxes(MeshAsset.MaxSolids).Load();
        Assert.Equal(256, mesh.Solids.Length);
        AssertBox(mesh.Solids[255], 510, 0, 0, 511, 1, 1);
        Refused(Boxes(MeshAsset.MaxSolids + 1).Build(), "more than 256");
    }

    [Test]
    public void DamagedCookedSolidsAreRefused()
    {
        byte[] good = WithSolid().CookBytes();
        const int Count = 20, Box = 48 + 14;
        var loader = new MeshLoader();

        void Bad(int offset, uint value)
        {
            byte[] damaged = (byte[])good.Clone();
            BinaryPrimitives.WriteUInt32LittleEndian(damaged.AsSpan(offset), value);
            Assert.Throws<WireFormatException>(() => loader.Parse(damaged, null!));
        }

        Assert.Equal(1, BinaryPrimitives.ReadInt32LittleEndian(good.AsSpan(Count)));
        foreach (uint count in new uint[] { 0, 2, 257, uint.MaxValue }) Bad(Count, count);
        for (int axis = 0; axis < 3; axis++)
        {
            Bad(Box + axis * 4, BitConverter.SingleToUInt32Bits(float.NaN));
            Bad(Box + axis * 4, BitConverter.SingleToUInt32Bits(1));                  // min equal to max
            Bad(Box + 12 + axis * 4, BitConverter.SingleToUInt32Bits(-1));            // max below min
            Bad(Box + 12 + axis * 4, BitConverter.SingleToUInt32Bits(float.PositiveInfinity));
        }

        for (int length = 0; length < good.Length; length++)
        {
            byte[] cut = good[..length];
            Assert.Throws<WireFormatException>(() => loader.Parse(cut, null!));
        }

        var random = new Random(99);
        for (int round = 0; round < 3000; round++)
        {
            byte[] damaged = Damage(good, random);
            try
            {
                loader.Parse(damaged, null!);
            }
            catch (WireFormatException)
            {
            }
        }
    }
}
