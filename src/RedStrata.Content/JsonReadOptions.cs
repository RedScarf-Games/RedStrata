using System.Text.Json;

namespace RedStrata.Content;

/// <summary>Shared JSON parsing options for content files.</summary>
internal static class JsonReadOptions
{
    /// <summary>Maximum JSON nesting depth accepted.</summary>
    public const int MaxDepth = 64;

    /// <summary>Maximum content file size in bytes.</summary>
    public const long MaxFileBytes = 4L << 20;

    /// <summary>Options with comments skipped and trailing commas allowed.</summary>
    public static JsonDocumentOptions Document => new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        MaxDepth = MaxDepth,
    };
}
