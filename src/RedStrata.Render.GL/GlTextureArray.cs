using System;
using System.Numerics;

namespace RedStrata.Render.GL;

/// <summary>
/// 2D texture array with mip levels, RGBA8 or one byte for each texel (<see cref="CreateSingleChannel"/>). NEAREST magnification, NEAREST_MIPMAP_LINEAR minification, REPEAT wrap.
/// Keeps a copy of every uploaded slice in memory and uploads it again after a context restore.
/// </summary>
public sealed unsafe class GlTextureArray : IDisposable, IGlResource
{
    private readonly GlApi _gl;
    private readonly byte[]?[] _slices; // Indexed by layer * MipCount + mip.
    private bool _generated;
    private bool _disposed;

    /// <summary>Allocates storage for every layer and mip level. Requires a current GL context.</summary>
    /// <exception cref="ArgumentOutOfRangeException">A size is out of range, or the graphics card does not allow that many layers.</exception>
    public GlTextureArray(GlApi gl, int width, int height, int layers, int mipCount)
        : this(gl, width, height, layers, mipCount, 4)
    {
    }

    private GlTextureArray(GlApi gl, int width, int height, int layers, int mipCount, int bytesPerTexel)
    {
        ArgumentNullException.ThrowIfNull(gl);
        if (width <= 0 || height <= 0 || layers <= 0 || layers > 4096)
        {
            throw new ArgumentOutOfRangeException(nameof(width), "Texture array dimensions must be positive and layers at most 4096.");
        }
        if (mipCount < 1 || mipCount > FullMipCount(width, height))
        {
            throw new ArgumentOutOfRangeException(nameof(mipCount), "Mip count does not fit the texture size.");
        }
        if (layers > gl.MaxTextureLayers)
        {
            throw new ArgumentOutOfRangeException(nameof(layers), layers,
                $"The texture array needs {layers} layers, but this graphics card ({gl.RendererName}) allows at most {gl.MaxTextureLayers}.");
        }
        _gl = gl;
        Width = width;
        Height = height;
        Layers = layers;
        MipCount = mipCount;
        BytesPerTexel = bytesPerTexel;

        _slices = new byte[]?[layers * mipCount];
        Allocate();
        gl.Register(this);
    }

    /// <summary>
    /// An array with one byte for each texel, a quarter of the memory, for maps of the game such as roads. A shader reads the byte as the red
    /// part, 0 to 1; green and blue are 0. Its texels are undefined until they are uploaded. Requires a current GL context.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">As for the constructor.</exception>
    public static GlTextureArray CreateSingleChannel(GlApi gl, int width, int height, int layers, int mipCount = 1) =>
        new(gl, width, height, layers, mipCount, 1);

    /// <summary>
    /// Creates the array and fills it. <paramref name="pixels"/> holds RGBA8 rows, top row first: for each layer all its mips, largest first.
    /// A side of a mip is half the one before, at least 1. With <paramref name="mips"/> = 1 the smaller mips are generated.
    /// </summary>
    public static GlTextureArray Create(GlApi gl, int width, int height, int layers, int mips, ReadOnlySpan<byte> pixels)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(layers);
        int fullMips = FullMipCount(width, height);
        if (mips < 1 || mips > fullMips)
        {
            throw new ArgumentOutOfRangeException(nameof(mips), mips, $"A {width} x {height} texture has 1 to {fullMips} mips.");
        }

        Int128 layerBytes = 0;
        for (int m = 0; m < mips; m++)
        {
            layerBytes += (Int128)MipSide(width, m) * MipSide(height, m) * 4;
        }

        if (layerBytes * layers != pixels.Length)
        {
            throw new ArgumentException($"{layers} layers of {width} x {height} with {mips} mips need {layerBytes * layers} bytes, not {pixels.Length}.", nameof(pixels));
        }

        var array = new GlTextureArray(gl, width, height, layers, mips == 1 ? fullMips : mips);
        for (int layer = 0; layer < layers; layer++)
        {
            for (int m = 0; m < mips; m++)
            {
                int bytes = MipSide(width, m) * MipSide(height, m) * 4;
                array.Upload(layer, m, pixels[..bytes]);
                pixels = pixels[bytes..];
            }
        }

        if (array.MipCount > mips)
        {
            array.GenerateMips();
        }

        return array;
    }

    internal bool IsDisposed => _disposed;

    /// <summary>GL texture name. It changes when the context is restored.</summary>
    public uint Handle { get; private set; }

    /// <summary>Layer width at mip 0.</summary>
    public int Width { get; }

    /// <summary>Layer height at mip 0.</summary>
    public int Height { get; }

    /// <summary>Number of layers.</summary>
    public int Layers { get; }

    /// <summary>Number of allocated mip levels.</summary>
    public int MipCount { get; }

    /// <summary>4 for RGBA8, 1 for an array of <see cref="CreateSingleChannel"/>.</summary>
    public int BytesPerTexel { get; }

    /// <summary>
    /// Uploads one layer and mip. Length must be the width times the height of the mip times <see cref="BytesPerTexel"/>; a side is at least 1.
    /// </summary>
    public void Upload(int layer, int mip, ReadOnlySpan<byte> rgba)
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(GlTextureArray));
        }
        if ((uint)layer >= (uint)Layers)
        {
            throw new ArgumentOutOfRangeException(nameof(layer));
        }
        if ((uint)mip >= (uint)MipCount)
        {
            throw new ArgumentOutOfRangeException(nameof(mip));
        }
        int w = MipSide(Width, mip);
        int h = MipSide(Height, mip);
        if (rgba.Length != w * h * BytesPerTexel)
        {
            throw new ArgumentException($"Mip {mip} is {w} x {h} and needs {w * h * BytesPerTexel} bytes, not {rgba.Length}.", nameof(rgba));
        }
        byte[] copy = _slices[layer * MipCount + mip] ??= new byte[rgba.Length];
        rgba.CopyTo(copy);
        Write(layer, mip, rgba);
    }

    /// <summary>
    /// Uploads a rectangle of one layer at mip 0, for a small change of a large map. The texels are its rows without gaps, the first at
    /// <paramref name="y"/>. The other mips stay: call <see cref="GenerateMips"/> if the array has them. In a layer without an upload so far,
    /// the texels around the rectangle become 0.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The layer is missing, or the rectangle is empty or not inside it.</exception>
    /// <exception cref="ArgumentException">The length is not width times height times <see cref="BytesPerTexel"/>.</exception>
    public void UploadRect(int layer, int x, int y, int width, int height, ReadOnlySpan<byte> texels)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if ((uint)layer >= (uint)Layers)
        {
            throw new ArgumentOutOfRangeException(nameof(layer));
        }
        if (width <= 0 || x < 0 || x > Width - width)
        {
            throw new ArgumentOutOfRangeException(nameof(x), $"Columns {x} to {(long)x + width} are not inside a width of {Width}.");
        }
        if (height <= 0 || y < 0 || y > Height - height)
        {
            throw new ArgumentOutOfRangeException(nameof(y), $"Rows {y} to {(long)y + height} are not inside a height of {Height}.");
        }
        int row = width * BytesPerTexel;
        if (texels.Length != (long)row * height)
        {
            throw new ArgumentException($"A rectangle of {width} x {height} needs {(long)row * height} bytes, not {texels.Length}.", nameof(texels));
        }

        byte[]? copy = _slices[layer * MipCount];
        if (copy is null)
        {
            // The whole layer once, so that the card and the copy for a lost context agree.
            copy = _slices[layer * MipCount] = new byte[Width * Height * BytesPerTexel];
            Write(layer, 0, copy);
        }

        for (int i = 0; i < height; i++)
        {
            texels.Slice(i * row, row).CopyTo(copy.AsSpan((((y + i) * Width) + x) * BytesPerTexel));
        }

        Write(layer, 0, x, y, width, height, texels);
    }

    /// <summary>Generates all mip levels from mip 0 on the GPU.</summary>
    public void GenerateMips()
    {
        _gl.BindTexture(GlConst.Texture2DArray, Handle);
        _gl.GenerateMipmap(GlConst.Texture2DArray);
        _generated = true;
        // The GPU has overwritten the smaller mips, so uploads made to them before no longer count.
        for (int i = 0; i < _slices.Length; i++)
        {
            if (i % MipCount != 0)
            {
                _slices[i] = null;
            }
        }
    }

    void IGlResource.Forget() => Handle = 0;

    void IGlResource.Create(GlApi gl)
    {
        Allocate();
        UploadCopies(0, 1);
        if (_generated)
        {
            _gl.BindTexture(GlConst.Texture2DArray, Handle);
            _gl.GenerateMipmap(GlConst.Texture2DArray);
        }
        UploadCopies(1, MipCount);
    }

    private void Allocate()
    {
        uint h = 0;
        _gl.GenTextures(1, &h);
        Handle = h;
        _gl.BindTexture(GlConst.Texture2DArray, h);
        _gl.PixelStorei(GlConst.UnpackAlignment, 1);
        for (int m = 0; m < MipCount; m++)
        {
            _gl.TexImage3D(GlConst.Texture2DArray, m, BytesPerTexel == 1 ? GlConst.R8 : GlConst.Rgba8, MipSide(Width, m), MipSide(Height, m),
                Layers, 0, Format, GlConst.UnsignedByte, null);
        }
        _gl.TexParameteri(GlConst.Texture2DArray, GlConst.TextureMagFilter, GlConst.Nearest);
        _gl.TexParameteri(GlConst.Texture2DArray, GlConst.TextureMinFilter, GlConst.NearestMipmapLinear);
        _gl.TexParameteri(GlConst.Texture2DArray, GlConst.TextureWrapS, GlConst.Repeat);
        _gl.TexParameteri(GlConst.Texture2DArray, GlConst.TextureWrapT, GlConst.Repeat);
        _gl.TexParameteri(GlConst.Texture2DArray, GlConst.TextureBaseLevel, 0);
        _gl.TexParameteri(GlConst.Texture2DArray, GlConst.TextureMaxLevel, MipCount - 1);
    }

    private void UploadCopies(int firstMip, int endMip)
    {
        for (int layer = 0; layer < Layers; layer++)
        {
            for (int mip = firstMip; mip < endMip; mip++)
            {
                if (_slices[layer * MipCount + mip] is { } copy)
                {
                    Write(layer, mip, copy);
                }
            }
        }
    }

    private uint Format => BytesPerTexel == 1 ? GlConst.Red : GlConst.Rgba;

    private void Write(int layer, int mip, ReadOnlySpan<byte> texels) =>
        Write(layer, mip, 0, 0, MipSide(Width, mip), MipSide(Height, mip), texels);

    private void Write(int layer, int mip, int x, int y, int width, int height, ReadOnlySpan<byte> texels)
    {
        _gl.BindTexture(GlConst.Texture2DArray, Handle);
        _gl.PixelStorei(GlConst.UnpackAlignment, 1);
        fixed (byte* p = texels)
        {
            _gl.TexSubImage3D(GlConst.Texture2DArray, mip, x, y, layer, width, height, 1, Format, GlConst.UnsignedByte, p);
        }
    }

    private static int MipSide(int side, int mip) => Math.Max(1, side >> mip);

    /// <summary>Mips down to 1 x 1.</summary>
    private static int FullMipCount(int width, int height) => BitOperations.Log2((uint)Math.Max(width, height)) + 1;

    /// <summary>Binds the array to texture unit <paramref name="unit"/>.</summary>
    internal void Bind(int unit)
    {
        _gl.ActiveTexture(GlConst.Texture0 + (uint)unit);
        _gl.BindTexture(GlConst.Texture2DArray, Handle);
    }

    /// <summary>Deletes the GL texture.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        _gl.Unregister(this);
        Array.Clear(_slices);
        uint h = Handle;
        _gl.DeleteTextures(1, &h);
    }
}
