using System;
using System.IO;
using System.Text.Json;
using RedStrata.Core.IO;

namespace Delve.Game;

/// <summary>User settings stored as a small JSON file.</summary>
public sealed class DelveSettings
{
    public const int MaxFileBytes = 16 * 1024;
    /// <summary>Smallest and largest render distance in chunks.</summary>
    public const int MinRenderDistance = 3, MaxRenderDistance = 20, DefaultRenderDistance = 8;

    public double MouseSensitivity { get; set; } = 0.0025;
    public double FovDegrees { get; set; } = 75;
    public double MasterVolume { get; set; } = 0.8;
    public double MusicVolume { get; set; } = 0.5;
    public double SfxVolume { get; set; } = 0.8;
    public int RenderDistanceChunks { get; set; } = DefaultRenderDistance;
    public bool ShowFps { get; set; }

    /// <summary>True when the file exists but could not be used, so these are the defaults. <see cref="Save"/> then keeps the old file.</summary>
    public bool FileUnusable { get; private set; }

    /// <summary>Clamps every value into its valid range (NaN becomes the default).</summary>
    public void Clamp()
    {
        MouseSensitivity = ClampD(MouseSensitivity, 0.0005, 0.01, 0.0025);
        FovDegrees = ClampD(FovDegrees, 50, 110, 75);
        MasterVolume = ClampD(MasterVolume, 0, 1, 0.8);
        MusicVolume = ClampD(MusicVolume, 0, 1, 0.5);
        SfxVolume = ClampD(SfxVolume, 0, 1, 0.8);
        RenderDistanceChunks = Math.Clamp(RenderDistanceChunks, MinRenderDistance, MaxRenderDistance);
    }

    /// <summary>Loads settings; any problem yields defaults or clamped values. Never throws for bad content.</summary>
    public static DelveSettings Load(string path)
    {
        var s = new DelveSettings();
        try
        {
            var files = new PhysicalFileSystem();
            if (!files.TryReadSmall(path, MaxFileBytes, out byte[] bytes))
            {
                s.FileUnusable = files.FileExists(path);
                return s;
            }
            var options = new JsonDocumentOptions { MaxDepth = 8, AllowTrailingCommas = true };
            using JsonDocument doc = JsonDocument.Parse(bytes, options);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                s.FileUnusable = true;
                return s;
            }
            foreach (JsonProperty p in doc.RootElement.EnumerateObject())
            {
                JsonElement e = p.Value;
                switch (p.Name)
                {
                    case "mouseSensitivity": if (TryNum(e, out double a)) { s.MouseSensitivity = a; } break;
                    case "fovDegrees": if (TryNum(e, out double b)) { s.FovDegrees = b; } break;
                    case "masterVolume": if (TryNum(e, out double c)) { s.MasterVolume = c; } break;
                    case "musicVolume": if (TryNum(e, out double d)) { s.MusicVolume = d; } break;
                    case "sfxVolume": if (TryNum(e, out double f)) { s.SfxVolume = f; } break;
                    case "renderDistanceChunks":
                        if (TryNum(e, out double r)) { s.RenderDistanceChunks = (int)Math.Clamp(r, 0, 1000); }
                        break;
                    case "showFps":
                        if (e.ValueKind == JsonValueKind.True || e.ValueKind == JsonValueKind.False) { s.ShowFps = e.GetBoolean(); }
                        break;
                }
            }
        }
        catch (Exception)
        {
            return new DelveSettings { FileUnusable = true };
        }
        s.Clamp();
        return s;
    }

    /// <summary>Writes settings to a temp file then moves it over the target. A file that could not be used is kept as <c>&lt;path&gt;.bad</c>.</summary>
    public void Save(string path)
    {
        Clamp();
        string? dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }
        string temp = path + ".tmp";
        using (FileStream fs = File.Create(temp))
        using (var w = new Utf8JsonWriter(fs, new JsonWriterOptions { Indented = true }))
        {
            w.WriteStartObject();
            w.WriteNumber("mouseSensitivity", MouseSensitivity);
            w.WriteNumber("fovDegrees", FovDegrees);
            w.WriteNumber("masterVolume", MasterVolume);
            w.WriteNumber("musicVolume", MusicVolume);
            w.WriteNumber("sfxVolume", SfxVolume);
            w.WriteNumber("renderDistanceChunks", RenderDistanceChunks);
            w.WriteBoolean("showFps", ShowFps);
            w.WriteEndObject();
        }
        if (FileUnusable && File.Exists(path))
        {
            File.Move(path, path + ".bad", true);
        }
        File.Move(temp, path, true);
        FileUnusable = false;
    }

    private static bool TryNum(JsonElement e, out double value)
    {
        value = 0;
        return e.ValueKind == JsonValueKind.Number && e.TryGetDouble(out value);
    }

    private static double ClampD(double v, double lo, double hi, double fallback)
    {
        if (double.IsNaN(v))
        {
            return fallback;
        }
        return Math.Clamp(v, lo, hi);
    }
}
