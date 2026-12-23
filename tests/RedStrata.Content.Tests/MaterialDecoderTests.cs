using System.Text.Json;
using RedStrata.Content.Materials;
using RedStrata.Testing;
using RedStrata.World;

namespace RedStrata.Content.Tests;

/// <summary>Tests for material declarations decoded from JSON.</summary>
public sealed class MaterialDecoderTests
{
    private static MaterialDecl? Decode(MaterialDecoder decoder, string key, string json, ContentDiagnostics diag)
    {
        using JsonDocument doc = JsonDocument.Parse(json);
        return decoder.Decode(ResourceKey.Parse(key), doc.RootElement, diag);
    }

    [Test]
    public void FlagsAndDefaultNameAreApplied()
    {
        var registry = new MaterialRegistry();
        var decoder = new MaterialDecoder(registry);
        var diag = new ContentDiagnostics();
        MaterialDecl? decl = Decode(decoder, "base:stone", "{\"flags\":[\"solid\",\"opaque\",\"collision\"]}", diag);
        Assert.False(diag.HasErrors);
        Assert.NotNull(decl);
        Assert.Equal("stone", decl!.DisplayName);
        Assert.True((decl.Flags & MaterialFlags.Solid) != 0);
        Assert.True((decl.Flags & MaterialFlags.Opaque) != 0);
        Assert.True((decl.Flags & MaterialFlags.Collision) != 0);
        Assert.True((decl.Flags & MaterialFlags.Fluid) == 0);
    }

    [Test]
    public void ExplicitNameIsUsed()
    {
        var registry = new MaterialRegistry();
        var decoder = new MaterialDecoder(registry);
        var diag = new ContentDiagnostics();
        MaterialDecl? decl = Decode(decoder, "base:water", "{\"name\":\"Water\",\"flags\":[\"fluid\"]}", diag);
        Assert.False(diag.HasErrors);
        Assert.Equal("Water", decl!.DisplayName);
        Assert.True((decl.Flags & MaterialFlags.Fluid) != 0);
    }

    [Test]
    public void UnknownFlagIsReported()
    {
        var decoder = new MaterialDecoder(new MaterialRegistry());
        var diag = new ContentDiagnostics();
        Decode(decoder, "base:glass", "{\"flags\":[\"sparkly\"]}", diag);
        Assert.True(diag.HasErrors);
    }

    [Test]
    public void NonObjectIsReported()
    {
        var decoder = new MaterialDecoder(new MaterialRegistry());
        var diag = new ContentDiagnostics();
        MaterialDecl? decl = Decode(decoder, "base:air", "[]", diag);
        Assert.True(diag.HasErrors);
        Assert.Null(decl);
    }

    [Test]
    public void DuplicateKeyIsReported()
    {
        var registry = new MaterialRegistry();
        var decoder = new MaterialDecoder(registry);
        var diag = new ContentDiagnostics();
        Decode(decoder, "base:dirt", "{}", diag);
        Assert.False(diag.HasErrors);
        Decode(decoder, "base:dirt", "{}", diag);
        Assert.True(diag.HasErrors);
    }
}
