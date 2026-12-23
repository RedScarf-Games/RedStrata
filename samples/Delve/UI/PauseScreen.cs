using RedStrata.UI;

namespace Delve;

/// <summary>In-game pause menu.</summary>
internal sealed class PauseScreen : IScreen
{
    private readonly IAppActions _app;
    private readonly ScreenStack _stack;

    public PauseScreen(IAppActions app, ScreenStack stack)
    {
        _app = app;
        _stack = stack;
    }

    public bool PausesGame => true;

    public void Update(UiContext ui, double dt)
    {
    }

    public void Draw(UiContext ui)
    {
        const float w = DelveUi.ButtonWidth;
        float h = DelveUi.ButtonHeight(ui);
        ui.Shade();
        DelveUi.LabelCentered(ui, "PAUSED", ui.Width * 0.5f, ui.Height * 0.2f, DelveUi.HeadingSize, DelveUi.Gold);
        float x = DelveUi.ColumnX(ui);
        float top = DelveUi.ColumnTop(ui, 0.38f, 3);
        if (ui.Button("pause_resume", "Resume", x, DelveUi.RowY(ui, top, 0), w, h))
        {
            _stack.Pop();
        }

        if (ui.Button("pause_settings", "Settings", x, DelveUi.RowY(ui, top, 1), w, h))
        {
            _stack.Push(new SettingsScreen(_app, _stack));
        }

        if (ui.Button("pause_quit", "Save & Quit to Menu", x, DelveUi.RowY(ui, top, 2), w, h))
        {
            _app.QuitToMenu();
        }
    }
}
