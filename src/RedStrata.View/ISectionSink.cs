using System;
using RedStrata.Meshing;

namespace RedStrata.View;

/// <summary>A section by chunk column and vertical index (cell y divided by 16).</summary>
internal readonly record struct SectionPos(int Cx, int Sy, int Cz);

/// <summary>Where finished meshes go. Disposing it removes all of them. Main thread only.</summary>
internal interface ISectionSink : IDisposable
{
    /// <summary>Grows each time the sink has lost all its meshes, because the graphics context is a new one.</summary>
    int ResetCount { get; }

    /// <summary>Shows a mesh in place of the previous one. It may be empty, and it is only valid during the call.</summary>
    void Set(SectionPos section, MeshBuffer mesh);

    void Remove(SectionPos section);
}
