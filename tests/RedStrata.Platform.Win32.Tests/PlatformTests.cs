using System;
using System.IO;
using System.Threading;
using RedStrata.Core.Diagnostics;
using RedStrata.Platform;
using RedStrata.Testing;

namespace RedStrata.Platform.Win32.Tests;

public sealed class PlatformTests
{
    private sealed class Counter : IAudioRenderCallback
    {
        public int Calls;

        public void Render(Span<short> interleaved) => Interlocked.Increment(ref Calls);
    }

    [Test(Category = "slow")]
    public void HasEverythingAGameNeeds()
    {
        GamePlatform platform = Win32Platform.Create();
        Assert.Equal(("windows", "", true), (platform.Name, platform.DataDirectory, platform.Log is null));
        Assert.Equal(Path.GetFullPath("data"), Win32Platform.Create("data").DataDirectory);
        Assert.True(platform.Assets.FileExists("RedStrata.Platform.Win32.dll"));
        Assert.True(platform.Clipboard is not null && platform.ShowError is not null && platform.DeviceInfo.Length > 0);
        using IGameWindow window = platform.CreateWindow(new GameWindowOptions { Width = 64, Height = 64, Hidden = true });
        Assert.True(window is IDesktopWindow and ISuspendableWindow);
        using IFontRasterizer? fonts = platform.CreateFonts!();
        Assert.True(fonts!.TryOpen("Segoe UI", 16, false, out _, out _));
        using IAudioOutput? audio = platform.CreateAudio!(new AudioFormat(44100, 2), Logger.None);
        var counter = new Counter();
        audio!.Start(counter);
        Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref counter.Calls) > 5, 5000));
    }
}
