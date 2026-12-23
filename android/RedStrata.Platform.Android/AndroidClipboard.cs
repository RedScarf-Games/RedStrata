using System;
using Android.Content;

namespace RedStrata.Platform.Android;

/// <summary>The clipboard of the system. Android lets a program read it only while it has the focus.</summary>
internal sealed class AndroidClipboard(Context context) : IClipboard
{
    private const int MaxChars = 64 * 1024;

    public string? GetText(int maxChars)
    {
        try
        {
            var manager = (ClipboardManager?)context.GetSystemService(Context.ClipboardService);
            using ClipData? clip = manager?.PrimaryClip;
            string? text = clip is { ItemCount: > 0 } ? clip.GetItemAt(0)?.CoerceToText(context) : null;
            return text is null || text.Length > Math.Min(maxChars, MaxChars) ? null : text;
        }
        catch (Java.Lang.Exception)
        {
            return null;
        }
    }

    public bool SetText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        try
        {
            var manager = (ClipboardManager?)context.GetSystemService(Context.ClipboardService);
            if (manager is null || text.Length > MaxChars)
            {
                return false;
            }

            manager.PrimaryClip = ClipData.NewPlainText("text", text);
            return true;
        }
        catch (Java.Lang.Exception)
        {
            return false;
        }
    }
}
