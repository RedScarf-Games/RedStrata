using System;
using System.IO;
using RedStrata.Core.Diagnostics;
using RedStrata.Core.IO;
using RedStrata.Fonts;

namespace RedStrata.Platform.Android;

/// <summary>
/// One font for every family name a game asks for: <c>fonts/regular.ttf</c> and <c>fonts/bold.ttf</c> of the assets, else the system font.
/// Without any readable file nothing opens and the game keeps the built-in font.
/// </summary>
internal sealed class AndroidFonts : IFontRasterizer
{
    private const string Family = "default";
    private const long MaxFontBytes = 32 << 20;

    private readonly FontSet _set = new();
    private readonly bool _ready;

    public AndroidFonts(IFileSystem assets, ILogSink sink)
    {
        var log = new Logger(sink, "Fonts");
        var system = new PhysicalFileSystem();
        FontFile? regular = Load(assets, "fonts/regular.ttf", log) ?? Load(system, "/system/fonts/Roboto-Regular.ttf", log);
        if (regular is null)
        {
            log.Warn("No font file could be read; only the built-in font is used.");
            return;
        }

        _set.Add(Family, regular, Load(assets, "fonts/bold.ttf", log));
        _ready = true;
    }

    public bool TryOpen(string family, float pixelSize, bool bold, out int font, out FontMetrics metrics)
    {
        font = 0;
        metrics = default;
        return _ready && _set.TryOpen(Family, pixelSize, bold, out font, out metrics);
    }

    public bool TryMeasure(int font, int codePoint, out GlyphMetrics m) => _set.TryMeasure(font, codePoint, out m);

    public bool Rasterize(int font, int codePoint, Span<byte> alpha8) => _set.Rasterize(font, codePoint, alpha8);

    public void Close(int font) => _set.Close(font);

    public void Dispose() => _set.Dispose();

    private static FontFile? Load(IFileSystem files, string path, Logger log)
    {
        try
        {
            if (!files.FileExists(path) || files.GetLength(path) > MaxFontBytes)
            {
                return null;
            }

            if (FontFile.TryLoad(files.ReadAllBytes(path), out FontFile? font, out string error))
            {
                return font;
            }

            log.Warn($"The font {path} could not be used: {error}");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            log.Warn($"The font {path} could not be read.", e);
        }

        return null;
    }
}
