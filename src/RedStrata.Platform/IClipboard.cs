namespace RedStrata.Platform;

/// <summary>The system text clipboard.</summary>
public interface IClipboard
{
    /// <summary>Clipboard text, or null if there is none, it is longer than <paramref name="maxChars"/> or it cannot be read.</summary>
    string? GetText(int maxChars);

    /// <summary>Replaces the clipboard with text. False if the clipboard could not be written.</summary>
    bool SetText(string text);
}
