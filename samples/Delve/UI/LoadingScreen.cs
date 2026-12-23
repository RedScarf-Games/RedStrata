using System;
using RedStrata.UI;

namespace Delve;

/// <summary>Covers the menu and the world while a world opens and its surroundings are built. It closes only through the app.</summary>
internal sealed class LoadingScreen(string worldName, Action cancel) : IScreen
{
    private const float BarWidth = 320, BarHeight = 12;

    public bool PausesGame => true;

    /// <summary>The player has seen it, or will before the next frame begins.</summary>
    public bool Drawn { get; private set; }

    /// <summary>Done so far, 0 to 1.</summary>
    public float Progress { get; set; }

    public void Update(UiContext ui, double dt)
    {
    }

    /// <summary>Back gives up. The app closes this screen.</summary>
    public bool OnBack()
    {
        cancel();
        return false;
    }

    public void Draw(UiContext ui)
    {
        float cx = ui.Width * 0.5f, y = ui.Height * 0.42f;
        ui.Shade(0xff0a0814);
        DelveUi.LabelCentered(ui, "LOADING", cx, y, DelveUi.HeadingSize, DelveUi.Gold);
        DelveUi.LabelCentered(ui, worldName, cx, y + 48, DelveUi.BodySize, DelveUi.TextDim);
        float x = cx - BarWidth * 0.5f;
        ui.Rect(x, y + 84, BarWidth, BarHeight, 0xff2b2733);
        ui.Rect(x, y + 84, BarWidth * Math.Clamp(Progress, 0, 1), BarHeight, DelveUi.Gold);
        Drawn = true;
    }
}
