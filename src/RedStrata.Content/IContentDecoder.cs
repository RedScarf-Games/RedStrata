using System.Text.Json;

namespace RedStrata.Content;

/// <summary>
/// Turns one merged content document into a typed value. Implementations must not throw on bad input;
/// they report problems to the diagnostics sink and return null to skip the entry.
/// </summary>
/// <typeparam name="T">Decoded content type.</typeparam>
public interface IContentDecoder<T> where T : class
{
    /// <summary>Content kind, the <c>data/&lt;kind&gt;/</c> folder name.</summary>
    string Kind { get; }

    /// <summary>Decodes one document. Returns null when the document is rejected.</summary>
    T? Decode(ResourceKey key, JsonElement json, ContentDiagnostics diag);
}
