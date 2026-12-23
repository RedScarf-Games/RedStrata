using System;

namespace RedStrata.Render.GL;

/// <summary>Shared element buffer holding the index pattern 0,1,2,0,2,3 per quad (u32), grown on demand.</summary>
public sealed unsafe class QuadIndexBuffer : IDisposable, IGlResource
{
    private const int MinQuads = 256;
    private readonly GlApi _gl;
    private bool _disposed;

    /// <summary>GL buffer name. It changes when the context is restored.</summary>
    public uint Handle { get; private set; }

    /// <summary>Number of quads the uploaded buffer can index.</summary>
    public int CapacityQuads { get; private set; }

    /// <summary>Creates an empty index buffer; call <see cref="EnsureQuads"/> before drawing.</summary>
    public QuadIndexBuffer(GlApi gl)
    {
        _gl = gl;
        uint h = 0;
        gl.GenBuffers(1, &h);
        Handle = h;
        gl.Register(this);
    }

    /// <summary>Writes the quad index pattern for <paramref name="quads"/> quads into <paramref name="dest"/>.</summary>
    public static void FillPattern(Span<uint> dest, int quads)
    {
        for (int q = 0; q < quads; q++)
        {
            uint b = (uint)(q * 4);
            int o = q * 6;
            dest[o] = b;
            dest[o + 1] = b + 1;
            dest[o + 2] = b + 2;
            dest[o + 3] = b;
            dest[o + 4] = b + 2;
            dest[o + 5] = b + 3;
        }
    }

    /// <summary>Grows the buffer so it can index at least <paramref name="quads"/> quads.</summary>
    public void EnsureQuads(int quads)
    {
        if (quads <= CapacityQuads)
        {
            return;
        }
        int newCap = Math.Max(quads, Math.Max(MinQuads, CapacityQuads * 2));
        Fill(GlConst.ElementArrayBuffer, newCap);
        CapacityQuads = newCap;
    }

    void IGlResource.Forget() => Handle = 0;

    void IGlResource.Create(GlApi gl)
    {
        uint h = 0;
        _gl.GenBuffers(1, &h);
        Handle = h;
        if (CapacityQuads > 0)
        {
            // Through the array target: the element target belongs to whichever vertex array is bound.
            Fill(GlConst.ArrayBuffer, CapacityQuads);
        }
    }

    private void Fill(uint target, int quads)
    {
        uint[] data = new uint[quads * 6];
        FillPattern(data, quads);
        _gl.BindBuffer(target, Handle);
        fixed (uint* p = data)
        {
            _gl.BufferData(target, (nint)(data.Length * sizeof(uint)), p, GlConst.StaticDraw);
        }
    }

    /// <summary>Deletes the GL buffer.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        _gl.Unregister(this);
        uint h = Handle;
        _gl.DeleteBuffers(1, &h);
        Handle = 0;
    }
}
