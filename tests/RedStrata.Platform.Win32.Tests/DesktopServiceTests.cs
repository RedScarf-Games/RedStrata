using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using RedStrata.Platform;
using RedStrata.Platform.Win32;
using RedStrata.Platform.Win32.Native;
using RedStrata.Testing;

namespace RedStrata.Platform.Win32.Tests;

public sealed class DesktopServiceTests
{
    [Test]
    public void DpiMaths()
    {
        Assert.Equal(1.0, Win32Dpi.ToScale(96));
        Assert.Equal(1.5, Win32Dpi.ToScale(144));
        Assert.Equal(1.0, Win32Dpi.ToScale(0));
        Assert.Equal(144u, Win32Dpi.FromMessage(144 | (144 << 16)));
        Assert.Equal(1200, Win32Dpi.Rescale(800, 96, 144));
        Assert.Equal(800, Win32Dpi.Rescale(1200, 144, 96));
        Assert.Equal(801, Win32Dpi.Rescale(801, 120, 120));
        Assert.Equal(7, Win32Dpi.Rescale(7, 0, 144));
        Assert.Equal(int.MaxValue, Win32Dpi.Rescale(int.MaxValue, 96, 192));
        POINT normal = Win32Dpi.OuterSize(800, 600, 96);
        POINT scaled = Win32Dpi.OuterSize(800, 600, 192);
        Assert.InRange(normal.X, 801, 850);
        Assert.InRange(normal.Y, 620, 660);
        Assert.True(scaled.Y > normal.Y, "the title bar grows with the DPI");
    }

    [Test]
    public void WaitTimeouts()
    {
        Assert.Equal(0u, Win32GameWindow.ToWaitMilliseconds(TimeSpan.Zero));
        Assert.Equal(0u, Win32GameWindow.ToWaitMilliseconds(TimeSpan.FromSeconds(-5)));
        Assert.Equal(1u, Win32GameWindow.ToWaitMilliseconds(TimeSpan.FromTicks(1)));
        Assert.Equal(250u, Win32GameWindow.ToWaitMilliseconds(TimeSpan.FromMilliseconds(250)));
        Assert.Equal((uint)int.MaxValue, Win32GameWindow.ToWaitMilliseconds(TimeSpan.MaxValue));
        Assert.Equal(uint.MaxValue, Win32GameWindow.ToWaitMilliseconds(Timeout.InfiniteTimeSpan));
    }

    [Test]
    public void EveryCursorShapeHasItsOwnSystemCursor()
    {
        nint[] handles = Enum.GetValues<CursorShape>().Select(s => User32.LoadCursorW(0, (nint)Win32GameWindow.CursorResource(s))).ToArray();
        Assert.False(handles.Contains(0));
        Assert.Equal(handles.Length, handles.Distinct().Count());
    }

    [Test]
    public void ClipboardTextIsBounded()
    {
        Assert.Equal("abc", Win32Clipboard.ReadText("abc\0junk", 3));
        Assert.Null(Win32Clipboard.ReadText("abcd", 3));
        Assert.Equal("abc", Win32Clipboard.ReadText("abc", 3));
        Assert.Equal("", Win32Clipboard.ReadText("\0", 0));
        Assert.Equal("", Win32Clipboard.ReadText("", 0));
        Assert.Null(new Win32Clipboard().GetText(-1));
    }

    [Test(Category = "slow")]
    public void ClipboardRoundTrip()
    {
        uint userClipboard = GetClipboardSequenceNumber();
        nint userStation = GetProcessWindowStation();
        nint station = CreateWindowStationW(0, 0, MaximumAllowed, 0);
        Assert.True(station != 0 && SetProcessWindowStation(station), "no separate window station");
        Exception? failure = null;
        try
        {
            nint desktop = CreateDesktopW("RedStrataTest", 0, 0, 0, MaximumAllowed, 0);
            Assert.True(desktop != 0, "no separate desktop");
            Exception? result = new InvalidOperationException("SetThreadDesktop failed");
            RunOn(desktop, () =>
            {
                try
                {
                    RoundTrip(desktop);
                    result = null;
                }
                catch (Exception e)
                {
                    result = e;
                }
            }).Join();
            failure = result;
            CloseDesktop(desktop);
        }
        finally
        {
            SetProcessWindowStation(userStation);
            CloseWindowStation(station);
        }

        Assert.Null(failure?.ToString(), failure?.Message);
        Assert.Equal(userClipboard, GetClipboardSequenceNumber(), "the user's clipboard changed");
    }

    private const uint MaximumAllowed = 0x02000000;

    [DllImport("user32.dll")]
    private static extern uint GetClipboardSequenceNumber();

    [DllImport("user32.dll")]
    private static extern nint GetProcessWindowStation();

    [DllImport("user32.dll")]
    private static extern nint CreateWindowStationW(nint name, uint flags, uint access, nint security);

    [DllImport("user32.dll")]
    private static extern bool SetProcessWindowStation(nint station);

    [DllImport("user32.dll")]
    private static extern bool CloseWindowStation(nint station);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint CreateDesktopW(string name, nint device, nint mode, uint flags, uint access, nint security);

    [DllImport("user32.dll")]
    private static extern bool CloseDesktop(nint desktop);

    [DllImport("user32.dll")]
    private static extern bool SetThreadDesktop(nint desktop);

    private static Thread RunOn(nint desktop, Action body)
    {
        var thread = new Thread(() =>
        {
            if (SetThreadDesktop(desktop))
            {
                body();
            }
        });
        thread.Start();
        return thread;
    }

    private static void RoundTrip(nint desktop)
    {
        var clipboard = new Win32Clipboard();
        string? saved = clipboard.GetText(int.MaxValue);
        Assert.True(saved is not null || User32.CountClipboardFormats() == 0, "the background clipboard holds something other than text");
        try
        {
            foreach (string text in new[] { "Проект \U0001F600\r\nline 2", "", new string('я', 100_000) })
            {
                Assert.True(clipboard.SetText(text));
                Assert.Equal(text, clipboard.GetText(100_000));
            }

            Assert.Null(clipboard.GetText(99_999));
            Assert.True(clipboard.SetText("\0a\0\0b\0"));
            Assert.Equal("ab", clipboard.GetText(100));
            WaitsForAnotherOwner(clipboard, desktop);
        }
        finally
        {
            if (saved is not null)
            {
                clipboard.SetText(saved);
            }
            else
            {
                Empty();
            }
        }

        Assert.Equal(saved, clipboard.GetText(int.MaxValue), "text not restored");

        static void Empty()
        {
            if (User32.OpenClipboard(0) != 0)
            {
                User32.EmptyClipboard();
                User32.CloseClipboard();
            }
        }
    }

    /// <summary>A short lock is waited out; a long one fails in bounded time.</summary>
    private static void WaitsForAnotherOwner(Win32Clipboard clipboard, nint desktop)
    {
        foreach ((int holdMilliseconds, bool succeeds) in new[] { (30, true), (1500, false) })
        {
            using var held = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            Thread holder = RunOn(desktop, () =>
            {
                nint owner = User32.CreateWindowExW(0, "STATIC", "", 0, 0, 0, 0, 0, -3, 0, 0, 0);
                bool open = User32.OpenClipboard(owner) != 0;
                held.Set();
                release.Wait(holdMilliseconds);
                if (open)
                {
                    User32.CloseClipboard();
                }

                User32.DestroyWindow(owner);
            });
            held.Wait();
            bool written = clipboard.SetText("held");
            release.Set();
            holder.Join();
            Assert.Equal(succeeds, written, $"held for {holdMilliseconds} ms");
        }
    }
}
