using System;
using System.Collections.Generic;
using System.Text.Json;
using RedStrata.World;

namespace RedStrata.Content.Materials;

/// <summary>A decoded material declaration, registered in the world's material registry.</summary>
/// <param name="Key">Resource key of the material.</param>
/// <param name="DisplayName">Display name; defaults to the key path.</param>
/// <param name="Flags">Behaviour flags.</param>
/// <param name="Id">Id assigned by the material registry.</param>
public sealed record MaterialDecl(ResourceKey Key, string DisplayName, MaterialFlags Flags, MaterialId Id);

/// <summary>
/// Decodes <c>data/materials/&lt;ns&gt;/&lt;path&gt;.json</c>. Fields: optional <c>"name"</c> string and optional
/// <c>"flags"</c> array of <c>solid</c>, <c>opaque</c>, <c>fluid</c>, <c>collision</c>. Invalid declarations are
/// reported and not registered.
/// </summary>
public sealed class MaterialDecoder : IContentDecoder<MaterialDecl>
{
    private const int MaxFlagEntries = 16;
    private const int MaxNameLength = 128;
    private readonly MaterialRegistry _registry;

    /// <summary>Creates a decoder that registers into <paramref name="registry"/>.</summary>
    public MaterialDecoder(MaterialRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        _registry = registry;
    }

    /// <inheritdoc />
    public string Kind => "materials";

    /// <inheritdoc />
    public MaterialDecl? Decode(ResourceKey key, JsonElement json, ContentDiagnostics diag)
    {
        ArgumentNullException.ThrowIfNull(diag);
        if (!key.IsValid || json.ValueKind != JsonValueKind.Object)
        {
            diag.Error("", "material must be a JSON object");
            return null;
        }

        string name = key.Path;
        if (json.TryGetProperty("name", out JsonElement nameEl))
        {
            if (nameEl.ValueKind != JsonValueKind.String || nameEl.GetString() is not { Length: > 0 } text || text.Length > MaxNameLength)
            {
                diag.Error("name", "name must be a non-empty string up to " + MaxNameLength + " characters");
                return null;
            }
            name = text;
        }

        MaterialFlags flags = MaterialFlags.None;
        if (json.TryGetProperty("flags", out JsonElement flagsEl))
        {
            if (flagsEl.ValueKind != JsonValueKind.Array)
            {
                diag.Error("flags", "flags must be an array of strings");
                return null;
            }
            int count = 0;
            foreach (JsonElement item in flagsEl.EnumerateArray())
            {
                if (++count > MaxFlagEntries)
                {
                    diag.Error("flags", "too many flags");
                    return null;
                }
                string? flagName = item.ValueKind == JsonValueKind.String ? item.GetString() : null;
                MaterialFlags bit = flagName switch
                {
                    "solid" => MaterialFlags.Solid,
                    "opaque" => MaterialFlags.Opaque,
                    "fluid" => MaterialFlags.Fluid,
                    "collision" => MaterialFlags.Collision,
                    _ => MaterialFlags.None,
                };
                if (bit == MaterialFlags.None)
                {
                    diag.Error("flags", "unknown material flag '" + (flagName ?? "<non-string>") + "'");
                    return null;
                }
                flags |= bit;
            }
        }

        if (_registry.TryGetMaterial(key.Value, out _))
        {
            diag.Error("", "material '" + key + "' is already registered");
            return null;
        }

        MaterialId id = _registry.RegisterMaterial(key.Value, flags);
        return new MaterialDecl(key, name, flags, id);
    }
}
