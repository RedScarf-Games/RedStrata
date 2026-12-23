using System;
using System.Collections.Generic;
using RedStrata.Gameplay;
using RedStrata.UI;

namespace Delve;

/// <summary>Title screen: new world, continue, settings, quit.</summary>
internal sealed class MainMenuScreen : IScreen
{
    private enum Mode
    {
        Main,
        NewWorld,
        Continue,
    }

    private readonly IAppActions _app;
    private readonly ScreenStack _stack;
    private Mode _mode;
    private string _name = "World";
    private string _seed = string.Empty;
    private SavedWorld[] _saves = [];
    private string[] _saveLabels = Array.Empty<string>();

    public MainMenuScreen(IAppActions app, ScreenStack stack)
    {
        _app = app;
        _stack = stack;
    }

    public bool PausesGame => true;

    public void Update(UiContext ui, double dt)
    {
    }

    /// <summary>Back leads to the main page, which stays open.</summary>
    public bool OnBack()
    {
        _mode = Mode.Main;
        return false;
    }

    public void Draw(UiContext ui)
    {
        float cx = ui.Width * 0.5f;
        ui.Shade(0xd90a0814);
        DelveUi.LabelCentered(ui, "STRATA DELVE", cx, ui.Height * 0.1f, DelveUi.TitleSize, DelveUi.Gold);
        string? status = _app.StatusMessage;
        bool instead = status is not null && ui.Touch; // The buttons of a small phone begin where the message would be.
        if (!instead)
        {
            DelveUi.LabelCentered(ui, "Dig deep. Craft. Survive.", cx, ui.Height * 0.1f + 70, DelveUi.BodySize, DelveUi.TextDim);
        }

        if (status is not null)
        {
            DelveUi.LabelCentered(ui, status, cx, ui.Height * 0.1f + (instead ? 70 : 100), DelveUi.BodySize, DelveUi.Danger);
        }

        switch (_mode)
        {
            case Mode.Main:
                DrawMain(ui);
                break;
            case Mode.NewWorld:
                DrawNewWorld(ui);
                break;
            default:
                DrawContinue(ui);
                break;
        }
    }

    private void DrawMain(UiContext ui)
    {
        float x = DelveUi.ColumnX(ui);
        float top = DelveUi.ColumnTop(ui, 0.42f, 4);
        const float w = DelveUi.ButtonWidth;
        float h = DelveUi.ButtonHeight(ui);
        if (ui.Button("menu_new", "New World", x, DelveUi.RowY(ui, top, 0), w, h))
        {
            _mode = Mode.NewWorld;
            return;
        }

        if (ui.Button("menu_continue", "Continue", x, DelveUi.RowY(ui, top, 1), w, h))
        {
            RefreshSaves();
            _mode = Mode.Continue;
            return;
        }

        if (ui.Button("menu_settings", "Settings", x, DelveUi.RowY(ui, top, 2), w, h))
        {
            _stack.Push(new SettingsScreen(_app, _stack));
            return;
        }

        if (ui.Button("menu_quit", "Quit", x, DelveUi.RowY(ui, top, 3), w, h))
        {
            _app.Quit();
        }
    }

    private void DrawNewWorld(UiContext ui)
    {
        float x = DelveUi.ColumnX(ui);
        const float w = DelveUi.ButtonWidth;
        float h = DelveUi.ButtonHeight(ui);
        float y = DelveUi.TopFor(ui, 0.4f, 24 + UiContext.TextFieldHeight + 16 + 24 + UiContext.TextFieldHeight + 24 + h * 2 + DelveUi.ButtonGap);
        DelveUi.Label(ui, "World name", x, y);
        y += 24;
        ui.TextField("nw_name", ref _name, 24, x, y, w);
        y += UiContext.TextFieldHeight + 16;
        DelveUi.Label(ui, "Seed (blank = random)", x, y);
        y += 24;
        if (ui.TextField("nw_seed", ref _seed, 19, x, y, w))
        {
            _seed = StripNonDigits(_seed);
        }

        y += UiContext.TextFieldHeight + 24;
        if (ui.Button("nw_create", "Create", x, y, w, h))
        {
            string name = _name.Trim();
            if (name.Length == 0)
            {
                name = "World";
            }

            ulong seed;
            if (_seed.Length == 0 || !ulong.TryParse(_seed, out seed))
            {
                seed = RandomSeed();
            }

            _app.NewWorld(name, seed);
            return;
        }

        y += h + DelveUi.ButtonGap;
        if (ui.Button("nw_back", "Back", x, y, w, h))
        {
            _mode = Mode.Main;
        }
    }

    private void DrawContinue(UiContext ui)
    {
        float x = DelveUi.ColumnX(ui);
        const float w = DelveUi.ButtonWidth;
        float h = DelveUi.ButtonHeight(ui);
        float top = ui.Height * 0.36f;
        float content = DelveUi.RowY(ui, 0, Math.Max(_saves.Length, 1)) - DelveUi.ButtonGap;
        float list = Math.Min(content, ui.Height - top - h - DelveUi.ButtonGap - 16);
        if (_saves.Length == 0)
        {
            DelveUi.LabelCentered(ui, "No saved worlds yet.", ui.Width * 0.5f, top, DelveUi.BodySize, DelveUi.TextDim);
        }

        float first = top - ui.BeginScroll("cont_list", x, top, w + 8, list, content);
        int chosen = -1;
        for (int i = 0; i < _saves.Length; i++)
        {
            float y = DelveUi.RowY(ui, first, i);
            if (y + h > top && y < top + list && ui.Button(new UiId("cont_slot", i), _saveLabels[i], x, y, w, h))
            {
                chosen = i;
            }
        }

        ui.EndScroll();
        if (chosen >= 0)
        {
            _app.ContinueWorld(_saves[chosen]);
            return;
        }

        if (ui.Button("cont_back", "Back", x, top + list + DelveUi.ButtonGap, w, h))
        {
            _mode = Mode.Main;
        }
    }

    private void RefreshSaves()
    {
        IReadOnlyList<SavedWorld> all = _app.ListSaves(); // newest first
        int n = all.Count;
        _saves = new SavedWorld[n];
        _saveLabels = new string[n];
        for (int i = 0; i < n; i++)
        {
            _saves[i] = all[i];
            _saveLabels[i] = all[i].Name + " - " + all[i].Seed.ToString();
        }
    }

    private static string StripNonDigits(string s)
    {
        var chars = new char[s.Length];
        int n = 0;
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] >= '0' && s[i] <= '9')
            {
                chars[n++] = s[i];
            }
        }

        return new string(chars, 0, n);
    }

    /// <summary>Wall-clock seed; fine here because it is UI input, not simulation.</summary>
    private static ulong RandomSeed()
    {
        ulong z = (ulong)DateTime.UtcNow.Ticks + 0x9E3779B97F4A7C15UL;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }
}
