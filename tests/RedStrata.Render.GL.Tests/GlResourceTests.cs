using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using RedStrata.Platform;
using RedStrata.Platform.Win32;
using RedStrata.Testing;

namespace RedStrata.Render.GL.Tests;

/// <summary>The part of <see cref="GlApi"/> that needs no graphics card.</summary>
public sealed unsafe class GlResourceTests
{
    private sealed class Item(string name, List<string> calls, Action? during = null) : IGlResource
    {
        public void Forget() => calls.Add("-" + name);

        public void Create(GlApi gl)
        {
            calls.Add("+" + name);
            during?.Invoke();
        }
    }

    [UnmanagedCallersOnly]
    private static byte* EsString(uint name) => (byte*)Marshal.StringToCoTaskMemUTF8(name == 0x1F02 ? "OpenGL ES 3.2 V@0502" : "Adreno (TM) 640");

    [UnmanagedCallersOnly]
    private static void EsInteger(uint name, int* value) => *value = name == 0x88FF ? 2048 : 0;

    [UnmanagedCallersOnly]
    private static nint Nothing() => 0;

    [Test]
    public void ObjectsComeBackInTheOrderOfCreation()
    {
        int loads = 0;
        var gl = new GlApi(name =>
        {
            loads++;
            return (nint)(delegate* unmanaged<nint>)&Nothing;
        });
        int first = loads;
        var restored = new List<string>();
        Item a = new("a", restored), b = new("b", restored), c = new("c", restored);
        gl.Register(a);
        gl.Register(b);
        gl.Register(c);
        gl.RestoreResources();
        Assert.Equal("-a -b -c +a +b +c", string.Join(' ', restored));
        Assert.Equal((1, first * 2), (gl.ContextGeneration, loads));

        gl.Unregister(b);
        gl.Unregister(b);
        restored.Clear();
        gl.RestoreResources();
        Assert.Equal("-a -c +a +c", string.Join(' ', restored));
        Assert.Equal(2, gl.ContextGeneration);
    }

    [Test]
    public void RegistrationIsOnceAndNotDuringARestore()
    {
        var gl = new GlApi(static _ => (nint)(delegate* unmanaged<nint>)&Nothing);
        var calls = new List<string>();
        var other = new Item("other", calls);
        Action? during = null;
        var item = new Item("a", calls, () => during!());
        gl.Register(item);
        Assert.Throws<InvalidOperationException>(() => gl.Register(item));
        Assert.Throws<ArgumentNullException>(() => gl.Register(null!));
        gl.Unregister(other); // Not registered: nothing happens.

        foreach (Action forbidden in new Action[] { () => gl.Register(other), () => gl.Unregister(item), gl.RestoreResources })
        {
            during = forbidden;
            Assert.Throws<InvalidOperationException>(gl.RestoreResources);
        }

        // The failed restore is over.
        gl.Register(other);
        gl.Unregister(item);
    }

    [Test]
    public void TheProfileComesFromTheVersion()
    {
        var unknown = new GlApi(static _ => (nint)(delegate* unmanaged<nint>)&Nothing);
        Assert.Equal((GraphicsProfile.Desktop33, "", 256), (unknown.Profile, unknown.RendererName, unknown.MaxTextureLayers));

        var es = new GlApi(static name => name switch
        {
            "glGetString" => (nint)(delegate* unmanaged<uint, byte*>)&EsString,
            "glGetIntegerv" => (nint)(delegate* unmanaged<uint, int*, void>)&EsInteger,
            _ => (nint)(delegate* unmanaged<nint>)&Nothing,
        });
        Assert.Equal((GraphicsProfile.Es30, "Adreno (TM) 640", 2048), (es.Profile, es.RendererName, es.MaxTextureLayers));
    }

    [Test(Category = "gl")]
    public void ARealContextTellsWhatItIs()
    {
        foreach (GraphicsProfile profile in Enum.GetValues<GraphicsProfile>())
        {
            Win32GameWindow window;
            try
            {
                window = Win32GameWindow.Create(new GameWindowOptions { Title = "RedStrata GL test", Width = 64, Height = 64, Hidden = true, Profile = profile });
            }
            catch (PlatformNotSupportedException e) when (profile == GraphicsProfile.Es30)
            {
                Console.WriteLine("note: " + e.Message);
                continue;
            }

            using (window)
            {
                Check(window, profile);
            }
        }
    }

    private static void Check(Win32GameWindow window, GraphicsProfile profile)
    {
        var gl = new GlApi(window.GetProcAddress);
        window.RecreateContext();
        gl.RestoreResources();
        Assert.Equal((profile, 1), (gl.Profile, gl.ContextGeneration));
        Assert.True(gl.RendererName.Length > 0 && gl.MaxTextureLayers >= 256);
        Assert.Equal(0u, gl.GetError());
    }
}
