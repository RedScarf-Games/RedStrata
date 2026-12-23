using RedStrata.UI;

namespace Delve;

/// <summary>Shown when the player dies.</summary>
internal sealed class DeathScreen(IAppActions app) : IScreen
{
    public bool PausesGame => true;

    public void Update(UiContext ui, double dt)
    {
    }

    public bool OnBack() => false; // the player has to choose

    public void Draw(UiContext ui)
    {
        const float w = DelveUi.ButtonWidth;
        float h = DelveUi.ButtonHeight(ui);
        ui.Shade(0xa6730505);
        DelveUi.LabelCentered(ui, "YOU DIED", ui.Width * 0.5f, ui.Height * 0.2f, DelveUi.TitleSize, DelveUi.Danger);
        float x = DelveUi.ColumnX(ui);
        float top = DelveUi.ColumnTop(ui, 0.45f, 2);
        if (ui.Button("death_respawn", "Respawn", x, DelveUi.RowY(ui, top, 0), w, h))
        {
            app.Respawn();
        }

        if (ui.Button("death_quit", "Quit to Menu", x, DelveUi.RowY(ui, top, 1), w, h))
        {
            app.QuitToMenu();
        }
    }
}

/// <summary>Shown after the Ember Heart is taken.</summary>
internal sealed class WinScreen(IAppActions app) : IScreen
{
    public bool PausesGame => true;

    public void Update(UiContext ui, double dt)
    {
    }

    public bool OnBack() => false; // the player has to choose

    public void Draw(UiContext ui)
    {
        const float w = DelveUi.ButtonWidth;
        float h = DelveUi.ButtonHeight(ui);
        ui.Shade(0x998c660d);
        float cx = ui.Width * 0.5f;
        DelveUi.LabelCentered(ui, "THE EMBER HEART IS YOURS", cx, ui.Height * 0.18f, 32, DelveUi.Gold);
        DelveUi.LabelCentered(ui, "The deep grows quiet. The world above is yours to shape.", cx, ui.Height * 0.18f + 60);
        float x = DelveUi.ColumnX(ui);
        float top = DelveUi.ColumnTop(ui, 0.45f, 2);
        if (ui.Button("win_continue", "Keep Playing", x, DelveUi.RowY(ui, top, 0), w, h))
        {
            app.ContinueAfterWin();
        }

        if (ui.Button("win_quit", "Quit to Menu", x, DelveUi.RowY(ui, top, 1), w, h))
        {
            app.QuitToMenu();
        }
    }
}
