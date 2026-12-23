namespace Delve.Game;

/// <summary>What the client has to do now, see <see cref="LoadingFlow.Next"/>.</summary>
public enum LoadingStep : byte
{
    /// <summary>Keep the loading screen.</summary>
    Wait,
    /// <summary>Open the world in this frame. Asked once.</summary>
    Open,
    /// <summary>Close the world, if it is open, and the loading screen: the player gave up, or the world did not open.</summary>
    Leave,
    /// <summary>Close the loading screen and play.</summary>
    Play,
    /// <summary>Close the loading screen and show the pause menu.</summary>
    Pause,
}

/// <summary>
/// Order of events while a world opens behind a loading screen. Opening blocks a frame for a moment, so the screen is shown first; then it stays
/// until the surroundings of the player are ready.
/// </summary>
public sealed class LoadingFlow
{
    /// <summary>Seconds after which the game begins anyway. A slower device shows holes, which fill while the player is in the world.</summary>
    public const double LongestWait = 8;

    private bool _asked;
    private bool _cancelled;
    private bool _pause;
    private double _waited;

    /// <summary>The game begins although the surroundings are not ready.</summary>
    public bool TimedOut { get; private set; }

    /// <summary>The player gives up.</summary>
    public void Cancel() => _cancelled = true;

    /// <summary>The game left the screen, so it must not go on by itself.</summary>
    public void Suspend() => _pause = true;

    /// <summary>Call once at the end of every frame.</summary>
    /// <param name="dt">Seconds since the previous frame.</param>
    /// <param name="shown">The loading screen has been drawn in an earlier frame.</param>
    /// <param name="open">The world is open.</param>
    /// <param name="ready">The surroundings of the player are ready.</param>
    public LoadingStep Next(double dt, bool shown, bool open, bool ready)
    {
        if (_cancelled || (_asked && !open))
        {
            return LoadingStep.Leave;
        }

        if (!_asked)
        {
            _asked = shown;
            return shown ? LoadingStep.Open : LoadingStep.Wait;
        }

        _waited += dt;
        if (!ready && _waited < LongestWait)
        {
            return LoadingStep.Wait;
        }

        TimedOut = !ready;
        return _pause ? LoadingStep.Pause : LoadingStep.Play;
    }
}
