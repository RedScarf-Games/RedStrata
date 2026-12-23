using System;
using Delve.Game;
using RedStrata.UI;

namespace Delve;

/// <summary>Player inventory with backpack, hotbar and a crafting list. Pauses nothing.</summary>
internal sealed class InventoryScreen : IScreen
{
    private readonly DelveGame _game;
    private readonly ScreenStack _stack;
    private readonly CraftingPanel _crafting;

    public InventoryScreen(DelveGame game, ScreenStack stack)
    {
        _game = game ?? throw new ArgumentNullException(nameof(game));
        _stack = stack ?? throw new ArgumentNullException(nameof(stack));
        _crafting = new CraftingPanel(game);
    }

    public bool PausesGame => false;

    public void Update(UiContext ui, double dt)
    {
    }

    public void OnClosed() => _game.CloseStation();

    public void Draw(UiContext ui)
    {
        const float pad = Pad;
        float titleH = HeaderHeight(ui);
        float slot = DelveUi.FitSlot(ui, pad * 3 + GridWidth(0) + 300, pad * 2 + titleH + GridHeight(0), 4);
        float gridW = GridWidth(slot), gridH = GridHeight(slot);
        float craftW = ui.Touch ? Math.Min(360, ui.Width - pad * 5 - gridW) : 250;
        float w = pad * 3 + gridW + craftW;
        float h = pad * 2 + titleH + gridH;
        float x = MathF.Round((ui.Width - w) * 0.5f);
        float y = MathF.Round((ui.Height - h) * 0.5f);

        ui.Shade();
        ui.Panel(x, y, w, h);

        string title = _game.OpenStation == CraftStation.Workbench ? "Workbench" : "Inventory";
        DrawHeader(ui, _game, _stack, title, x, y, w);

        float gy = y + pad + titleH;
        DrawGrid(ui, _game, x + pad, gy, slot);
        _crafting.Draw(ui, x + pad * 2 + gridW, gy, craftW, gridH);

        FinishFrame(ui, _game, x, y, w, h);
    }

    /// <summary>Space inside the edges of the panel.</summary>
    internal const float Pad = 8;

    private const float Gap = 4, HotbarGap = 14, CloseSize = 56;

    /// <summary>9 slots of this size.</summary>
    internal static float GridWidth(float slot) => 9 * slot + 8 * Gap;

    /// <summary>3 backpack rows, a gap and the hotbar row.</summary>
    internal static float GridHeight(float slot) => 4 * slot + 2 * Gap + HotbarGap;

    /// <summary>Room for <see cref="DrawHeader"/> above the content.</summary>
    internal static float HeaderHeight(UiContext ui) => ui.Touch ? CloseSize + Pad : 16;

    /// <summary>
    /// Draws the title. A finger hides what is under it and is not there between two taps, so on a touch screen the header shows the item that is
    /// carried. A button closes the screen there, because the button that opened it is hidden.
    /// </summary>
    internal static void DrawHeader(UiContext ui, DelveGame game, ScreenStack stack, string title, float x, float y, float w)
    {
        if (!ui.Touch)
        {
            DelveUi.Label(ui, title, x + Pad, y + Pad);
            return;
        }

        const float middle = Pad + CloseSize * 0.5f;
        DelveUi.Label(ui, title, x + Pad * 2, y + middle - DelveUi.HeadingSize * 0.5f, DelveUi.HeadingSize);
        if (ui.Button("close", "X", x + w - Pad - CloseSize, y + Pad, CloseSize, CloseSize))
        {
            stack.Pop();
        }

        ItemStack carried = game.Cursor;
        if (carried.IsEmpty)
        {
            return;
        }

        const float icon = 48;
        float ix = x + Pad * 5 + ui.MeasureText(title, DelveUi.HeadingSize), ty = y + middle - DelveUi.BodySize * 0.5f;
        DelveUi.Icon(ui, game.Content, carried.Item, ix, y + middle - icon * 0.5f, icon);
        string name = game.Content.Item(carried.Item).Name;
        DelveUi.Label(ui, name, ix + icon + 8, ty);
        if (carried.Count > 1)
        {
            DelveUi.Label(ui, UiNumbers.TimesOf(carried.Count), ix + icon + 16 + ui.MeasureText(name, DelveUi.BodySize), ty, color: DelveUi.Gold);
        }
    }

    /// <summary>Draws backpack (slots 9..35) above the hotbar (0..8) and handles clicks.</summary>
    internal static void DrawGrid(UiContext ui, DelveGame game, float x, float y, float size)
    {
        float step = size + Gap;
        Inventory inv = game.Inventory;
        for (int row = 0; row < 3; row++)
        {
            for (int col = 0; col < 9; col++)
            {
                int slot = Inventory.HotbarSize + row * 9 + col;
                DoSlot(ui, game, inv, slot, x + col * step, y + row * step, size);
            }
        }

        float hy = y + 3 * step - Gap + HotbarGap;
        for (int col = 0; col < 9; col++)
        {
            DoSlot(ui, game, inv, col, x + col * step, hy, size);
        }
    }

    /// <summary>Draws the cursor stack at the mouse and drops it when clicking outside the panel.</summary>
    internal static void FinishFrame(UiContext ui, DelveGame game, float px, float py, float pw, float ph)
    {
        ui.Interact("panel", px, py, pw, ph, out _); // takes the clicks that no slot took
        if (ui.Interact("outside", 0, 0, ui.Width, ui.Height, out _) && !game.Cursor.IsEmpty)
        {
            game.DropCursor();
        }

        ItemStack cur = game.Cursor;
        if (cur.IsEmpty || ui.Touch)
        {
            return;
        }

        const float size = DelveUi.SlotSize * 0.8f;
        float mx = ui.Pointer.X - size * 0.5f;
        float my = ui.Pointer.Y - size * 0.5f;
        DelveUi.Icon(ui, game.Content, cur.Item, mx, my, size);
        if (cur.Count > 1)
        {
            string t = UiNumbers.Of(cur.Count);
            DelveUi.Label(ui, t, mx + size - ui.MeasureText(t, DelveUi.SmallSize), my + size - DelveUi.SmallSize, DelveUi.SmallSize);
        }
    }

    private static void DoSlot(UiContext ui, DelveGame game, Inventory inv, int slot, float x, float y, float size)
    {
        ItemStack stack = inv[slot];
        bool left = DelveUi.Slot(ui, new UiId("slot", slot), game.Content, in stack, x, y, size, slot == game.SelectedSlot);
        bool right = ui.RightClicked(x, y, size, size);
        if (left)
        {
            if (ui.Shift && game.Cursor.IsEmpty && !stack.IsEmpty)
            {
                ShiftMove(game, inv, slot);
            }
            else
            {
                game.ClickSlot(slot, false);
            }
        }
        else if (right)
        {
            game.ClickSlot(slot, true);
        }
    }

    /// <summary>Moves a whole stack between hotbar and backpack by picking it up and placing it into matching or empty slots.</summary>
    private static void ShiftMove(DelveGame game, Inventory inv, int from)
    {
        bool fromHotbar = from < Inventory.HotbarSize;
        int start = fromHotbar ? Inventory.HotbarSize : 0;
        int end = fromHotbar ? Inventory.Size : Inventory.HotbarSize;
        game.ClickSlot(from, false);
        for (int j = start; j < end && !game.Cursor.IsEmpty; j++)
        {
            ItemStack t = inv[j];
            ItemStack c = game.Cursor;
            if (t.IsEmpty || (t.Item == c.Item && t.Count < game.Content.Item(t.Item).MaxStack))
            {
                game.ClickSlot(j, false);
            }
        }

        if (!game.Cursor.IsEmpty)
        {
            game.ClickSlot(from, false);
        }
    }
}
