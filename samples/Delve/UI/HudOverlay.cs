using System;
using Delve.Assets;
using Delve.Game;
using RedStrata.Core.Mathematics;
using RedStrata.UI;

namespace Delve;

/// <summary>In-game heads-up display: crosshair, hotbar, vitals, depth, toasts, screen tints and debug text.</summary>
internal sealed class HudOverlay
{
    private const int MaxToasts = 4;
    private const double SurfaceY = 64;
    private const double ItemNameSeconds = 2;
    private const double DebugRefreshSeconds = 0.25;

    private readonly DelveContent _content;
    private readonly string[] _toastText = new string[MaxToasts];
    private readonly double[] _toastLife = new double[MaxToasts];
    private readonly int _heartFull = DelveAtlas.IndexOf("ui/heart_full");
    private readonly int _heartHalf = DelveAtlas.IndexOf("ui/heart_half");
    private readonly int _heartEmpty = DelveAtlas.IndexOf("ui/heart_empty");
    private readonly int _foodFull = DelveAtlas.IndexOf("ui/food_full");
    private readonly int _foodHalf = DelveAtlas.IndexOf("ui/food_half");
    private readonly int _foodEmpty = DelveAtlas.IndexOf("ui/food_empty");
    private readonly int _bubble = DelveAtlas.IndexOf("ui/bubble");

    private int _toastCount;
    private double _time;
    private double _itemNameTimer;
    private int _lastSelected = -1;
    private ItemId _lastItem;
    private string _itemName = string.Empty;
    private int _lastDepth = int.MinValue;
    private string _depthText = string.Empty;
    private long _lastDay = long.MinValue;
    private string _dayText = string.Empty;
    private double _debugTimer;
    private int _lastFps = -1;
    private string _fpsText = string.Empty;
    private string _debugFps = string.Empty;
    private string _debugPos = string.Empty;
    private string _debugMesh = string.Empty;
    private string _debugLight = string.Empty;

    public HudOverlay(DelveContent content)
    {
        _content = content ?? throw new ArgumentNullException(nameof(content));
    }

    /// <summary>Stays above the toasts for as long as it is set.</summary>
    public string? Warning { get; set; }

    /// <summary>Queues a toast; the oldest is dropped when four are showing.</summary>
    public void PushToast(string text, double seconds = 3)
    {
        if (_toastCount == MaxToasts)
        {
            for (int i = 1; i < MaxToasts; i++)
            {
                _toastText[i - 1] = _toastText[i];
                _toastLife[i - 1] = _toastLife[i];
            }

            _toastCount--;
        }

        _toastText[_toastCount] = text;
        _toastLife[_toastCount] = Math.Max(0.1, seconds);
        _toastCount++;
    }

    /// <summary>Left edge, upper edge and width of the hotbar in the last frame, in UI units. It ends near the lower edge of the window.</summary>
    public (float X, float Y, float W) Hotbar { get; private set; }

    /// <summary>Advances timers.</summary>
    public void Update(double dt)
    {
        _time += dt;
        _debugTimer += dt;
        if (_itemNameTimer > 0)
        {
            _itemNameTimer -= dt;
        }

        int write = 0;
        for (int i = 0; i < _toastCount; i++)
        {
            double life = _toastLife[i] - dt;
            if (life > 0)
            {
                _toastText[write] = _toastText[i];
                _toastLife[write] = life;
                write++;
            }
        }

        _toastCount = write;
    }

    /// <summary>Draws everything. While <paramref name="active"/>, a tap on the hotbar selects a slot.</summary>
    public void Draw(UiContext ui, DelveGame game, in PlayerView view, bool active, bool showDebug, bool showFps, double fps, int sections, int quads)
    {
        DrawTints(ui, view);
        DrawCrosshair(ui);

        // Fingers need larger cells, and room for the stick on the left and the jump button on the right.
        const float gap = 2, thumb = 215;
        float slot = ui.Touch ? Math.Clamp(MathF.Floor((ui.Width - thumb * 2) / 9 - gap), DelveUi.SlotSize, 56) : DelveUi.SlotSize;
        float barW = 9 * slot + 8 * gap;
        float bx = MathF.Round((ui.Width - barW) * 0.5f);
        float by = ui.Height - slot - 6;
        Hotbar = (bx, by, barW);

        Inventory inv = game.Inventory;
        for (int i = 0; i < Inventory.HotbarSize; i++)
        {
            ItemStack st = inv[i];
            float x = bx + i * (slot + gap);
            DelveUi.Cell(ui, _content, in st, x, by, slot, i == view.SelectedSlot);
            if (ui.Touch && active && ui.Interact(new UiId("hotbar", i), x, by, slot + gap, slot + 6, out _))
            {
                game.SelectSlot(i);
            }
        }

        const float icon = 16;
        float rowY = by - icon - 4;
        DrawHearts(ui, view, bx, rowY, icon);
        DrawFood(ui, view, bx + barW, rowY, icon);
        if (view.Air < 10 || view.HeadInWater)
        {
            int bubbles = Math.Clamp((int)Math.Ceiling(view.Air), 0, 10);
            for (int i = 0; i < bubbles; i++)
            {
                ui.Sprite(_bubble, bx + barW - (i + 1) * icon, rowY - icon - 2, icon, icon);
            }
        }

        DrawHeldName(ui, inv, in view, rowY - icon - 6 - DelveUi.BodySize);
        DrawTopLeft(ui, game, in view);
        DrawToasts(ui);
        if (showDebug)
        {
            DrawDebug(ui, game, in view, fps, sections, quads);
        }
        else if (showFps)
        {
            if ((int)fps != _lastFps)
            {
                _lastFps = (int)fps;
                _fpsText = "FPS " + _lastFps.ToString();
            }

            DelveUi.Label(ui, _fpsText, 8, 56);
        }
    }

    private void DrawTints(UiContext ui, in PlayerView view)
    {
        if (view.InLava)
        {
            ui.Shade(0x59ff660d);
        }
        else if (view.HeadInWater)
        {
            ui.Shade(0x4d1a40a6);
        }

        if (view.HurtFlash > 0)
        {
            ui.Shade(DelveUi.Fade(0xffd90000, (float)Math.Clamp(view.HurtFlash, 0, 1) * 0.45f));
        }

        if (view.Health > 0 && view.Health <= 4)
        {
            double phase = _time * 1.5 % 1.0;
            double tri = phase < 0.5 ? phase * 2 : 2 - phase * 2;
            ui.Shade(DelveUi.Fade(0xffb30000, 0.05f + 0.12f * (float)tri));
        }
    }

    private static void DrawCrosshair(UiContext ui)
    {
        const float len = 8;
        float cx = MathF.Round(ui.Width * 0.5f);
        float cy = MathF.Round(ui.Height * 0.5f);
        ui.Rect(cx - len, cy - 0.5f, len * 2, 1, 0xbfffffff);
        ui.Rect(cx - 0.5f, cy - len, 1, len * 2, 0xbfffffff);
    }

    private void DrawHearts(UiContext ui, in PlayerView view, float x, float y, float size)
    {
        for (int i = 0; i < 10; i++)
        {
            double v = view.Health - i * 2;
            int layer = v >= 2 ? _heartFull : v >= 1 ? _heartHalf : _heartEmpty;
            ui.Sprite(layer, x + i * size, y, size, size);
        }
    }

    private void DrawFood(UiContext ui, in PlayerView view, float right, float y, float size)
    {
        for (int i = 0; i < 10; i++)
        {
            double v = view.Hunger - i * 2;
            int layer = v >= 2 ? _foodFull : v >= 1 ? _foodHalf : _foodEmpty;
            ui.Sprite(layer, right - (10 - i) * size, y, size, size);
        }
    }

    private void DrawHeldName(UiContext ui, Inventory inv, in PlayerView view, float y)
    {
        ItemStack held = inv[Math.Clamp(view.SelectedSlot, 0, Inventory.HotbarSize - 1)];
        ItemId item = held.IsEmpty ? default : held.Item;
        if (view.SelectedSlot != _lastSelected || item != _lastItem)
        {
            _lastSelected = view.SelectedSlot;
            _lastItem = item;
            _itemName = item.IsNone ? string.Empty : _content.Item(item).Name;
            _itemNameTimer = ItemNameSeconds;
        }

        if (_itemNameTimer <= 0 || _itemName.Length == 0)
        {
            return;
        }

        float a = (float)Math.Min(1.0, _itemNameTimer);
        DelveUi.LabelCentered(ui, _itemName, ui.Width * 0.5f, y, color: DelveUi.Fade(0xffffffff, a));
    }

    private void DrawTopLeft(UiContext ui, DelveGame game, in PlayerView view)
    {
        double above = SurfaceY - view.Feet.Y;
        int depth = above > 0 ? (int)Math.Floor(above) : 0;
        if (depth != _lastDepth)
        {
            _lastDepth = depth;
            _depthText = depth <= 0 ? "Surface" : "Depth " + UiNumbers.Of(depth) + " m";
        }

        long day = game.Clock.Day + 1;
        if (day != _lastDay)
        {
            _lastDay = day;
            _dayText = "Day " + day.ToString();
        }

        DelveUi.Label(ui, _depthText, 8, 8);
        DelveUi.Label(ui, _dayText, 8, 28);
    }

    /// <summary>Draws <see cref="Warning"/>. Draw does so too; the pause menu needs it once more above its shade.</summary>
    public void DrawWarning(UiContext ui)
    {
        const float pad = 4, size = DelveUi.BodySize, y = 10;
        if (Warning is not { } warning) return;
        float w = ui.MeasureText(warning, size), x = (ui.Width - w) * 0.5f;
        ui.Rect(x - pad, y - pad, w + pad * 2, size + pad * 2, 0xff0d081a);
        DelveUi.Label(ui, warning, x, y, size, DelveUi.Danger);
    }

    private void DrawToasts(UiContext ui)
    {
        const float pad = 4, size = DelveUi.BodySize;
        float y = 10;
        if (Warning is not null)
        {
            DrawWarning(ui);
            y += size + pad * 2 + 3;
        }

        for (int i = 0; i < _toastCount; i++)
        {
            string t = _toastText[i];
            float a = (float)Math.Min(1.0, _toastLife[i] / 0.5);
            float w = ui.MeasureText(t, size);
            float x = (ui.Width - w) * 0.5f;
            ui.Rect(x - pad, y - pad, w + pad * 2, size + pad * 2, DelveUi.Fade(0xb30d081a, a));
            DelveUi.Label(ui, t, x, y, size, DelveUi.Fade(0xfffff2cc, a));
            y += size + pad * 2 + 3;
        }
    }

    private void DrawDebug(UiContext ui, DelveGame game, in PlayerView view, double fps, int sections, int quads)
    {
        if (_debugTimer >= DebugRefreshSeconds || _debugFps.Length == 0)
        {
            _debugTimer = 0;
            _debugFps = "FPS " + ((int)fps).ToString();
            _debugPos = "XYZ " + view.Feet.X.ToString("0.0") + " " + view.Feet.Y.ToString("0.0") + " " + view.Feet.Z.ToString("0.0");
            _debugMesh = "Sections " + sections.ToString() + " Quads " + quads.ToString();
            Int3 cell = view.Feet.FloorToCell();
            _debugLight = game.Columns.TryGetLight(cell, out int sky, out int block)
                ? "Light sky " + sky.ToString() + " block " + block.ToString()
                : "Light unknown";
        }

        DelveUi.Label(ui, _debugFps, 8, 56);
        DelveUi.Label(ui, _debugPos, 8, 76);
        DelveUi.Label(ui, _debugMesh, 8, 96);
        DelveUi.Label(ui, _debugLight, 8, 116);
    }
}
