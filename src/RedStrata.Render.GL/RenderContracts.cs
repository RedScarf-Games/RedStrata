namespace RedStrata.Render.GL;

/// <summary>Per-frame environment settings.</summary>
/// <param name="SkyR">Sky / fog colour red, 0..1.</param>
/// <param name="SkyG">Sky / fog colour green, 0..1.</param>
/// <param name="SkyB">Sky / fog colour blue, 0..1.</param>
/// <param name="FogStart">Distance where fog starts, metres.</param>
/// <param name="FogEnd">Distance of full fog, metres.</param>
/// <param name="Daylight">Directional light strength 0..1 (emissive vertices ignore it).</param>
/// <param name="BlockR">Block light colour red.</param>
/// <param name="BlockG">Block light colour green.</param>
/// <param name="BlockB">Block light colour blue.</param>
/// <param name="MinLight">Minimum brightness so caves are never fully black.</param>
/// <param name="Time">Seconds, for animated effects.</param>
public readonly record struct RenderEnvironment(float SkyR, float SkyG, float SkyB, float FogStart, float FogEnd, float Daylight,
    float BlockR = 1f, float BlockG = 0.85f, float BlockB = 0.6f, float MinLight = 0.04f, float Time = 0f)
{
    /// <summary>
    /// In a perspective view, fog distances are measured level from the point that the camera looks at
    /// (<see cref="Camera.FocusDistance"/>), as a parallel view does, not from the eye: for a camera that orbits a point. Without such a
    /// point they are measured from the eye.
    /// </summary>
    public bool FogFromFocus { get; init; }
}

/// <summary>Draw statistics for the last frame.</summary>
/// <param name="Sections">Sections drawn after culling.</param>
/// <param name="Quads">Quads drawn.</param>
/// <param name="ResidentSections">Sections with GPU buffers.</param>
public readonly record struct RenderStats(int Sections, int Quads, int ResidentSections);
