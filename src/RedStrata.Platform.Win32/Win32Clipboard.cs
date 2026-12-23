using System;
using System.Threading;
using RedStrata.Platform;
using RedStrata.Platform.Win32.Native;

namespace RedStrata.Platform.Win32;

/// <summary>
/// Windows clipboard text. NUL characters are left out when writing, because readers stop at the first one. Another program can hold the clipboard for a moment, so opening it is retried for a short time.
/// </summary>
public sealed class Win32Clipboard : IClipboard
{
    private const uint CfUnicodeText = 13;
    private const uint GmemMoveable = 2;
    private const int OpenAttempts = 10;
    private const int RetryMilliseconds = 10;

    /// <summary>Parent of windows that only receive messages (HWND_MESSAGE).</summary>
    private const nint MessageOnlyParent = -3;

    /// <inheritdoc/>
    public unsafe string? GetText(int maxChars)
    {
        if (!OperatingSystem.IsWindows() || maxChars < 0 || User32.IsClipboardFormatAvailable(CfUnicodeText) == 0 || !TryOpen(0))
        {
            return null;
        }

        try
        {
            nint memory = User32.GetClipboardData(CfUnicodeText);
            if (memory == 0)
            {
                return null;
            }

            void* data = (void*)Kernel32.GlobalLock(memory);
            if (data == null)
            {
                return null;
            }

            try
            {
                // One character past the limit is enough to see that the text is too long.
                ulong chars = Kernel32.GlobalSize(memory) / sizeof(char);
                int readable = (int)Math.Min(chars, Math.Min((ulong)maxChars + 1, int.MaxValue));
                return ReadText(new ReadOnlySpan<char>(data, readable), maxChars);
            }
            finally
            {
                Kernel32.GlobalUnlock(memory);
            }
        }
        finally
        {
            User32.CloseClipboard();
        }
    }

    /// <inheritdoc/>
    public bool SetText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        nint memory = CopyToGlobal(text.Replace("\0", string.Empty, StringComparison.Ordinal));
        if (memory == 0)
        {
            return false;
        }

        // Emptying the clipboard makes the opening window its owner, and writing needs an owner. The data outlives that window.
        nint owner = User32.CreateWindowExW(0, "STATIC", string.Empty, 0, 0, 0, 0, 0, MessageOnlyParent, 0, 0, 0);
        try
        {
            if (owner == 0 || !TryOpen(owner))
            {
                return false;
            }

            try
            {
                if (User32.EmptyClipboard() == 0 || User32.SetClipboardData(CfUnicodeText, memory) == 0)
                {
                    return false;
                }

                // The system owns the memory now.
                memory = 0;
                return true;
            }
            finally
            {
                User32.CloseClipboard();
            }
        }
        finally
        {
            if (memory != 0)
            {
                Kernel32.GlobalFree(memory);
            }

            if (owner != 0)
            {
                User32.DestroyWindow(owner);
            }
        }
    }

    /// <summary>Text up to the first NUL (or the end of the block), or null if it is longer than <paramref name="maxChars"/>.</summary>
    internal static string? ReadText(ReadOnlySpan<char> block, int maxChars)
    {
        int length = block.IndexOf('\0');
        if (length < 0)
        {
            length = block.Length;
        }

        return length > maxChars ? null : new string(block[..length]);
    }

    /// <summary>Copies the text and a terminator into movable global memory. Returns 0 on failure.</summary>
    private static unsafe nint CopyToGlobal(string text)
    {
        nint memory = Kernel32.GlobalAlloc(GmemMoveable, ((nuint)text.Length + 1) * sizeof(char));
        if (memory == 0)
        {
            return 0;
        }

        char* target = (char*)Kernel32.GlobalLock(memory);
        if (target == null)
        {
            Kernel32.GlobalFree(memory);
            return 0;
        }

        text.CopyTo(new Span<char>(target, text.Length));
        target[text.Length] = '\0';
        Kernel32.GlobalUnlock(memory);
        return memory;
    }

    private static bool TryOpen(nint owner)
    {
        for (int attempt = 1; ; attempt++)
        {
            if (User32.OpenClipboard(owner) != 0)
            {
                return true;
            }

            if (attempt == OpenAttempts)
            {
                return false;
            }

            Thread.Sleep(RetryMilliseconds);
        }
    }
}
