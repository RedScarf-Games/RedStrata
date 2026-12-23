namespace RedStrata.View;

/// <summary>What far terrain has to know about the land that is drawn over it. Main thread only.</summary>
internal interface INearLand
{
    /// <summary>Changes whenever another property or a result may have changed.</summary>
    long CoverVersion { get; }

    /// <summary>Chunk in the middle of the square that can be covered.</summary>
    (int X, int Z) CoverCenter { get; }

    /// <summary>Chunks from the middle to where the land is loaded; -1 if nothing is covered.</summary>
    int LoadRadius { get; }

    /// <summary>
    /// Chunks from the middle to where the land stays for now. Land further out may be shown too, but goes as soon as the middle moves by a
    /// chunk, so that far terrain has to be there in time.
    /// </summary>
    int LastingRadius { get; }

    /// <summary>All sections of the chunk column are on the screen, wherever it is.</summary>
    bool IsShown(int cx, int cz);
}
