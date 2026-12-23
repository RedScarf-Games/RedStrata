using System.Text.Json;

namespace RedStrata.Content;

/// <summary>Deep merge of a child JSON object over its parent: child wins, objects merge recursively, other values replace.</summary>
internal static class JsonMerge
{
    /// <summary>
    /// Writes the merged object. When <paramref name="stripParentKey"/> is true the top-level "parent" property is omitted.
    /// Both elements must be objects.
    /// </summary>
    public static void WriteObject(Utf8JsonWriter writer, JsonElement child, JsonElement parent, bool stripParentKey)
    {
        writer.WriteStartObject();
        foreach (JsonProperty cp in child.EnumerateObject())
        {
            if (stripParentKey && cp.NameEquals("parent")) continue;
            writer.WritePropertyName(cp.Name);
            if (cp.Value.ValueKind == JsonValueKind.Object
                && parent.TryGetProperty(cp.Name, out JsonElement pv)
                && pv.ValueKind == JsonValueKind.Object)
            {
                WriteObject(writer, cp.Value, pv, false);
            }
            else
            {
                cp.Value.WriteTo(writer);
            }
        }
        foreach (JsonProperty pp in parent.EnumerateObject())
        {
            if (child.TryGetProperty(pp.Name, out _)) continue;
            writer.WritePropertyName(pp.Name);
            pp.Value.WriteTo(writer);
        }
        writer.WriteEndObject();
    }
}
