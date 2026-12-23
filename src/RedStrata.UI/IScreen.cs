namespace RedStrata.UI;

/// <summary>A screen on the <see cref="ScreenStack"/>, such as a menu. Widgets work and draw in <see cref="Draw"/>.</summary>
public interface IScreen
{
    /// <summary>The game should stand still while this screen is open, also under another one.</summary>
    bool PausesGame { get; }

    /// <summary>Once per frame for the top screen, before drawing.</summary>
    void Update(UiContext ui, double dt);

    /// <summary>Once per frame, also for screens under the top one: their widgets then get no input.</summary>
    void Draw(UiContext ui);

    /// <summary>Escape, or later Android Back or a gamepad button. True: close me, unless this call closed or replaced screens itself.</summary>
    bool OnBack() => true;

    /// <summary>After the screen left the stack.</summary>
    void OnClosed()
    {
    }
}
