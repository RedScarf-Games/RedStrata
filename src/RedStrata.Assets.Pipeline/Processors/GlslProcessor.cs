using System;
using System.Collections.Generic;
using System.Text;
using RedStrata.Assets.Pipeline.Cooking;

namespace RedStrata.Assets.Pipeline.Processors;

/// <summary>
/// Cooks GLSL shader sources (.glsl, .vert, .frag). Expands line-based
/// <c>#include "path"</c> directives, recording every file read as a dependency.
/// Include paths resolve relative to the including file first, then from the source root.
/// </summary>
public sealed class GlslProcessor : IAssetProcessor
{
    private const int MaxIncludeDepth = 32;
    private const int MaxOutputBytes = 16 * 1024 * 1024;

    private static readonly string[] s_extensions = { ".glsl", ".vert", ".frag" };

    /// <inheritdoc />
    public string Id => "glsl-include";

    /// <inheritdoc />
    public int Version => 1;

    /// <inheritdoc />
    public string Settings => string.Empty;

    /// <inheritdoc />
    public IReadOnlyList<string> Extensions => s_extensions;

    /// <inheritdoc />
    public uint FourCC => AssetTypes.Shader;

    /// <inheritdoc />
    public byte[] Process(ProcessContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Source.Length > MaxOutputBytes)
        {
            throw ProcessorSupport.Fail(context, "shader source exceeds 16 MiB");
        }

        var stack = new List<string> { context.RelativePath };
        var sb = new StringBuilder();
        Expand(context, context.RelativePath, context.Source, stack, sb);

        byte[] result = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(sb.ToString());
        if (result.Length > MaxOutputBytes)
        {
            throw ProcessorSupport.Fail(context, "expanded shader exceeds 16 MiB");
        }

        return result;
    }

    private static void Expand(ProcessContext ctx, string relativeFile, byte[] data, List<string> stack, StringBuilder sb)
    {
        string text = ProcessorSupport.DecodeUtf8(ctx, data);
        if (text.Length > 0 && text[0] == '﻿')
        {
            text = text.Substring(1);
        }

        string[] lines = text.Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i].TrimEnd('\r');
            if (TryParseInclude(line, out string? target))
            {
                ExpandInclude(ctx, relativeFile, target!, stack, sb);
            }
            else
            {
                sb.Append(line);
            }

            if (i < lines.Length - 1)
            {
                sb.Append('\n');
            }

            if (sb.Length > MaxOutputBytes)
            {
                throw ProcessorSupport.Fail(ctx, "expanded shader exceeds 16 MiB");
            }
        }
    }

    private static void ExpandInclude(ProcessContext ctx, string fromFile, string target, List<string> stack, StringBuilder sb)
    {
        if (target.Length == 0)
        {
            throw ProcessorSupport.Fail(ctx, "empty #include path");
        }

        if (stack.Count > MaxIncludeDepth)
        {
            throw ProcessorSupport.Fail(ctx, $"#include nesting exceeds {MaxIncludeDepth} levels at \"{target}\"");
        }

        string local = ProcessContext.ResolveRelative(fromFile, target);
        string rooted = ProcessContext.ResolveRelative(fromFile, "/" + target);

        string resolved;
        byte[]? data = null;
        if (ctx.TryReadDependency(local, out data))
        {
            resolved = local;
        }
        else if (ctx.TryReadDependency(rooted, out data))
        {
            resolved = rooted;
        }
        else
        {
            throw ProcessorSupport.Fail(ctx, $"#include \"{target}\" not found (tried \"{local}\" and \"{rooted}\")");
        }

        if (stack.Contains(resolved))
        {
            throw ProcessorSupport.Fail(ctx, $"#include cycle through \"{resolved}\"");
        }

        stack.Add(resolved);
        Expand(ctx, resolved, data!, stack, sb);
        stack.RemoveAt(stack.Count - 1);
    }

    /// <summary>
    /// Recognises a line of the form <c>#include "path"</c> with optional leading
    /// and trailing whitespace. Anything else after the closing quote is not an include.
    /// </summary>
    private static bool TryParseInclude(string line, out string? target)
    {
        target = null;
        int i = 0;
        while (i < line.Length && (line[i] == ' ' || line[i] == '\t'))
        {
            i++;
        }

        if (string.CompareOrdinal(line, i, "#include", 0, 8) != 0)
        {
            return false;
        }

        i += 8;
        while (i < line.Length && (line[i] == ' ' || line[i] == '\t'))
        {
            i++;
        }

        if (i >= line.Length || line[i] != '"')
        {
            return false;
        }

        int start = i + 1;
        int end = line.IndexOf('"', start);
        if (end < 0)
        {
            return false;
        }

        for (int j = end + 1; j < line.Length; j++)
        {
            if (line[j] != ' ' && line[j] != '\t')
            {
                return false;
            }
        }

        target = line.Substring(start, end - start);
        return true;
    }
}
