using System;
using System.Threading;
using RedStrata.Platform;
using RedStrata.Platform.Win32;
using RedStrata.Platform.Win32.Audio;
using RedStrata.Testing;

namespace RedStrata.Platform.Win32.Tests;

public sealed class InputAndAudioTests
{
    private sealed class SilentCallback : IAudioRenderCallback
    {
        public int Calls;

        public void Render(Span<short> interleaved)
        {
            interleaved.Clear();
            Interlocked.Increment(ref Calls);
        }
    }

    [Test]
    public void MapsNewKeys()
    {
        Assert.Equal((int)Key.Delete, (int)Win32GameWindow.MapKey(0x2E, 0));
        Assert.Equal((int)Key.Minus, (int)Win32GameWindow.MapKey(0xBD, 0));
        Assert.Equal((int)Key.Equals, (int)Win32GameWindow.MapKey(0xBB, 0));
        Assert.Equal((int)Key.F6, (int)Win32GameWindow.MapKey(0x75, 0));
        Assert.Equal((int)Key.F7, (int)Win32GameWindow.MapKey(0x76, 0));
        Assert.Equal((int)Key.F8, (int)Win32GameWindow.MapKey(0x77, 0));
        Assert.Equal((int)Key.F9, (int)Win32GameWindow.MapKey(0x78, 0));
        Assert.Equal((int)Key.F10, (int)Win32GameWindow.MapKey(0x79, 0));
        Assert.Equal((int)Key.F12, (int)Win32GameWindow.MapKey(0x7B, 0));
        Assert.Equal((int)Key.F11, (int)Win32GameWindow.MapKey(0x7A, 0));
        Assert.Equal((int)Key.F5, (int)Win32GameWindow.MapKey(0x74, 0));
    }

    [Test]
    public void TypedCharFilterDropsControlCharacters()
    {
        var buffer = new char[Win32GameWindow.TypedCharsMax];
        int count = 0;
        Assert.True(Win32GameWindow.TryAppendTypedChar(buffer, ref count, 'a'));
        Assert.False(Win32GameWindow.TryAppendTypedChar(buffer, ref count, 0x01));
        Assert.False(Win32GameWindow.TryAppendTypedChar(buffer, ref count, '\t'));
        Assert.True(Win32GameWindow.TryAppendTypedChar(buffer, ref count, '\b'));
        Assert.True(Win32GameWindow.TryAppendTypedChar(buffer, ref count, '\r'));
        Assert.Equal(3, count);
        Assert.Equal('a', buffer[0]);
        Assert.Equal('\b', buffer[1]);
    }

    [Test]
    public void TypedCharBufferIsBoundedAndRolls()
    {
        var pending = new char[Win32GameWindow.TypedCharsMax];
        var readable = new char[Win32GameWindow.TypedCharsMax];
        int count = 0;
        for (int i = 0; i < 40; i++)
        {
            Win32GameWindow.TryAppendTypedChar(pending, ref count, 'x');
        }

        Assert.Equal(32, count);
        Win32GameWindow.RollTypedChars(pending, ref count, readable, out int readableCount);
        Assert.Equal(32, readableCount);
        Assert.Equal(0, count);
        Assert.Equal('x', readable[31]);
    }

    [Test]
    public void WinMmOpensAndDisposesCleanly()
    {
        // Works with and without a sound device.
        Assert.True(WinMmAudioOutput.TryCreate(new AudioFormat(44100, 2), out WinMmAudioOutput? output));
        for (int i = 0; i < 2; i++)
        {
            var cb = new SilentCallback();
            output!.Start(cb);
            Assert.True(output.IsRunning);
            Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref cb.Calls) >= 6, 5000));
            output.Stop();
            Assert.False(output.IsRunning);
            int calls = cb.Calls;
            Thread.Sleep(50);
            Assert.Equal(calls, cb.Calls);
        }

        output!.Dispose();
        output.Dispose();
        Assert.Throws<ObjectDisposedException>(() => output.Start(new SilentCallback()));
        Assert.False(WinMmAudioOutput.TryCreate(new AudioFormat(100, 2), out _) || WinMmAudioOutput.TryCreate(new AudioFormat(44100, 9), out _));
    }
}
