using System;
using Delve.Assets;
using Delve.Game;
using RedStrata.UI;

namespace Delve;

/// <summary>Furnace screen: input, fuel and output slots with burn and progress indicators above the inventory grid.</summary>
internal sealed class FurnaceScreen : IScreen
{
    private readonly DelveGame _game;
    private readonly ScreenStack _stack;
    private readonly int _flameLayer = DelveAtlas.IndexOf("ui/flame");
    private readonly int _arrowLayer = DelveAtlas.IndexOf("ui/arrow");

    public FurnaceScreen(DelveGame game, ScreenStack stack)
    {
        _game = game ?? throw new ArgumentNullException(nameof(game));
        _stack = stack ?? throw new ArgumentNullException(nameof(stack));
    }

    public bool PausesGame => false;

    public void Update(UiContext ui, double dt)
    {
        if (_game.OpenFurnace is null)
        {
            _stack.Pop();
        }
    }

    public void OnClosed() => _game.CloseStation();

    public void Draw(UiContext ui)
    {
        FurnaceView? maybe = _game.OpenFurnace;
        if (maybe is null)
        {
            return;
        }

        FurnaceView f = maybe.Value;
        const float pad = InventoryScreen.Pad, gap = 4;
        const float flameH = 24, flameW = flameH * 0.8f, arrowW = 32, arrowH = 24;
        float titleH = InventoryScreen.HeaderHeight(ui);
        float size = DelveUi.FitSlot(ui, pad * 2 + InventoryScreen.GridWidth(0), pad * 2 + titleH + flameH + gap * 2 + 10 + InventoryScreen.GridHeight(0), 6);
        float topH = size * 2 + flameH + gap * 2;
        float w = InventoryScreen.GridWidth(size) + pad * 2;
        float h = pad * 2 + titleH + topH + 10 + InventoryScreen.GridHeight(size);
        float x = MathF.Round((ui.Width - w) * 0.5f);
        float y = MathF.Round((ui.Height - h) * 0.5f);

        ui.Shade();
        ui.Panel(x, y, w, h);
        InventoryScreen.DrawHeader(ui, _game, _stack, "Furnace", x, y, w);

        float top = y + pad + titleH;
        float sx = x + (w - (size * 3 + 70)) * 0.5f;

        ItemStack input = f.Input;
        ItemStack fuel = f.Fuel;
        ItemStack output = f.Output;
        if (DelveUi.Slot(ui, "furnace_input", _game.Content, in input, sx, top, size))
        {
            _game.ClickFurnace(FurnaceSystem.InputSlot);
        }

        float fy = top + size + gap;
        float fx = sx + (size - flameW) * 0.5f;
        ui.Sprite(_flameLayerOrZero(), fx, fy, flameW, flameH, 0xff333333);
        double burn = Math.Clamp(f.Burn01, 0, 1);
        if (burn > 0)
        {
            float bh = flameH * (float)burn;
            ui.Sprite(_flameLayerOrZero(), fx, fy + flameH - bh, flameW, bh);
        }

        if (DelveUi.Slot(ui, "furnace_fuel", _game.Content, in fuel, sx, fy + flameH + gap, size))
        {
            _game.ClickFurnace(FurnaceSystem.FuelSlot);
        }

        float ax = sx + size + 16;
        float ay = top + size + gap + (flameH - arrowH) * 0.5f;
        ui.Sprite(_arrowLayerOrZero(), ax, ay, arrowW, arrowH, 0xff333333);
        double prog = Math.Clamp(f.Progress01, 0, 1);
        if (prog > 0)
        {
            ui.Sprite(_arrowLayerOrZero(), ax, ay, arrowW * (float)prog, arrowH);
        }

        float ox = sx + size + 32 + arrowW + 6;
        if (DelveUi.Slot(ui, "furnace_output", _game.Content, in output, ox, ay - (size - arrowH) * 0.5f, size))
        {
            _game.ClickFurnace(FurnaceSystem.OutputSlot);
        }

        InventoryScreen.DrawGrid(ui, _game, x + pad, top + topH + 10, size);
        InventoryScreen.FinishFrame(ui, _game, x, y, w, h);
    }

    private int _flameLayerOrZero() => Math.Max(0, _flameLayer);

    private int _arrowLayerOrZero() => Math.Max(0, _arrowLayer);
}
