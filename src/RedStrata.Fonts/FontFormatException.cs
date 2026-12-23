using System;

namespace RedStrata.Fonts;

/// <summary>The data is not a font that can be read: damaged, of an unsupported kind, or beyond a limit.</summary>
public sealed class FontFormatException : Exception
{
    public FontFormatException(string message)
        : base(message)
    {
    }
}
