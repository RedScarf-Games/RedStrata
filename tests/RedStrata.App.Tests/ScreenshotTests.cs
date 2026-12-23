using System;
using System.IO;
using RedStrata.Assets.Images;
using RedStrata.Testing;

namespace RedStrata.App.Tests;

public sealed class ScreenshotTests
{
    /// <summary>2 x 2: red, green / blue, transparent white.</summary>
    private static readonly byte[] Rgba = [255, 0, 0, 255, 0, 255, 0, 255, 0, 0, 255, 255, 255, 255, 255, 0];

    [Test]
    public void TheExtensionPicksTheFormat()
    {
        string directory = Path.Combine(Path.GetTempPath(), "rs-app-" + Guid.NewGuid().ToString("N"));
        try
        {
            string png = Path.Combine(directory, "a.b.PNG"), bmp = Path.Combine(directory, "a.png.bmp");
            Screenshot.Write(png, 2, 2, Rgba);
            RgbaImage image = Png.Decode(File.ReadAllBytes(png));
            Assert.Equal("2 2", $"{image.Width} {image.Height}");
            Assert.SequenceEqual(Rgba, image.Pixels);

            // A row of 6 bytes is padded to 8.
            Screenshot.Write(bmp, 2, 2, Rgba);
            byte[] expected =
            [
                (byte)'B', (byte)'M', 70, 0, 0, 0, 0, 0, 0, 0, 54, 0, 0, 0,
                40, 0, 0, 0, 2, 0, 0, 0, 2, 0, 0, 0, 1, 0, 24, 0, 0, 0, 0, 0, 16, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
                255, 0, 0, 255, 255, 255, 0, 0,
                0, 0, 255, 0, 255, 0, 0, 0,
            ];
            Assert.SequenceEqual(expected, File.ReadAllBytes(bmp));

            Assert.Throws<ArgumentException>(() => Screenshot.Write(Path.Combine(directory, "x.jpg"), 2, 2, Rgba));
            Assert.Throws<ArgumentException>(() => Screenshot.Write(Path.Combine(directory, "x.png"), 2, 3, Rgba));
            Assert.Throws<ArgumentException>(() => Screenshot.Write(" ", 2, 2, Rgba));
            Assert.Equal(2, Directory.GetFiles(directory).Length);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, true);
            }
        }
    }

    [Test]
    public void ReadRgbaIsOpaqueAndStartsWithTheTopRow()
    {
        var window = new FakeWindow { Width = 2, Height = 3 };
        byte[] pixels = Screenshot.ReadRgba(window);
        Assert.SequenceEqual(new byte[] { 0, 2, 7, 255, 1, 2, 7, 255, 0, 1, 7, 255, 1, 1, 7, 255, 0, 0, 7, 255, 1, 0, 7, 255 }, pixels);
        window.Width = 0;
        Assert.Throws<InvalidOperationException>(() => Screenshot.ReadRgba(window));
    }
}
