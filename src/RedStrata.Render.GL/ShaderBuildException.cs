using System;

namespace RedStrata.Render.GL;

/// <summary>A failed compile or link, with the log of the driver.</summary>
internal sealed class ShaderBuildException(string log, bool linking)
    : InvalidOperationException((linking ? "Shader link failed: " : "Shader compile failed: ") + log)
{
    public string Log { get; } = log;

    public bool Linking { get; } = linking;
}
