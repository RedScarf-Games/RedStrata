namespace RedStrata.App;

/// <summary>What <see cref="FrameLoop"/> calls within a frame, in this order.</summary>
internal interface IFrameCallbacks
{
    void Frame(double dt);

    void Step(double dt);

    void Draw();

    /// <summary>The frame is drawn and still in the back buffer. <paramref name="last"/>: no other frame follows.</summary>
    void Drawn(bool last);
}
