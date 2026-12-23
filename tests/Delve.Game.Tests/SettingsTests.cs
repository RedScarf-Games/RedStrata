using System.IO;
using RedStrata.Testing;

namespace Delve.Game.Tests;

/// <summary>Tests for DelveSettings persistence.</summary>
public sealed class SettingsTests
{
    private static string TempFile() => Path.Combine(Path.GetTempPath(), "delve-settings-" + System.Guid.NewGuid().ToString("N") + ".json");

    [Test]
    public void RoundTrip()
    {
        string p = TempFile();
        try
        {
            var s = new DelveSettings { MouseSensitivity = 0.005, FovDegrees = 90, MasterVolume = 0.3, RenderDistanceChunks = 12, ShowFps = true };
            s.Save(p);
            DelveSettings l = DelveSettings.Load(p);
            Assert.Equal(0.005, l.MouseSensitivity);
            Assert.Equal(90.0, l.FovDegrees);
            Assert.Equal(0.3, l.MasterVolume);
            Assert.Equal(12, l.RenderDistanceChunks);
            Assert.True(l.ShowFps);
        }
        finally { File.Delete(p); }
    }

    [Test]
    public void BadFilesGiveDefaults()
    {
        string p = TempFile();
        try
        {
            Assert.Equal(75.0, DelveSettings.Load(p).FovDegrees);
            File.WriteAllText(p, "{ not json");
            Assert.Equal(75.0, DelveSettings.Load(p).FovDegrees);
            File.WriteAllText(p, "{\"fovDegrees\": 100, \"pad\": \"" + new string('x', 20000) + "\"}");
            Assert.Equal(75.0, DelveSettings.Load(p).FovDegrees);
        }
        finally { File.Delete(p); }
    }

    [Test]
    public void AnUnusableFileIsKeptWhenSettingsAreSaved()
    {
        string p = TempFile();
        try
        {
            Assert.False(DelveSettings.Load(p).FileUnusable, "a missing file is no problem");
            foreach (string text in new[] { "{ not json", "[1]", "{\"pad\": \"" + new string('x', DelveSettings.MaxFileBytes) + "\"}" })
            {
                File.WriteAllText(p, text);
                DelveSettings s = DelveSettings.Load(p);
                Assert.True(s.FileUnusable);
                Assert.Equal(text, File.ReadAllText(p));
                s.FovDegrees = 90;
                s.Save(p);
                Assert.Equal(text, File.ReadAllText(p + ".bad"));
                DelveSettings l = DelveSettings.Load(p);
                Assert.False(l.FileUnusable);
                Assert.Equal(90.0, l.FovDegrees);
            }

            // A file that cannot be opened now is not replaced either.
            using (new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                DelveSettings s = DelveSettings.Load(p);
                Assert.True(s.FileUnusable);
                Assert.Throws<IOException>(() => s.Save(p));
            }
            Assert.Equal(90.0, DelveSettings.Load(p).FovDegrees);
        }
        finally
        {
            File.Delete(p);
            File.Delete(p + ".bad");
            File.Delete(p + ".tmp");
        }
    }

    [Test]
    public void ValuesClampedAndUnknownIgnored()
    {
        string p = TempFile();
        try
        {
            File.WriteAllText(p, "{\"fovDegrees\": 500, \"masterVolume\": -2, \"renderDistanceChunks\": 1, \"showFps\": \"yes\", \"bogus\": [1,2]}");
            DelveSettings l = DelveSettings.Load(p);
            Assert.Equal(110.0, l.FovDegrees);
            Assert.Equal(0.0, l.MasterVolume);
            Assert.Equal(3, l.RenderDistanceChunks);
            Assert.False(l.ShowFps);
        }
        finally { File.Delete(p); }
    }

    [Test]
    public void RenderDistanceIsClampedToTheSupportedRange()
    {
        var s = new DelveSettings { RenderDistanceChunks = 1000 };
        s.Clamp();
        Assert.Equal(DelveSettings.MaxRenderDistance, s.RenderDistanceChunks);
        Assert.True(DelveSettings.MaxRenderDistance * 16 > 150, "farther than the old limit of 150 m");
    }
}
