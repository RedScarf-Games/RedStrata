using System;
using Delve.Assets;
using Delve.Game;
using RedStrata.UI;

namespace Delve;

/// <summary>Looks and small drawing helpers shared by the HUD and all screens. Positions and sizes are UI units, colours 0xAARRGGBB.</summary>
internal static class DelveUi
{
    /// <summary>Text sizes; multiples of 8 are exact in the 8x8 font.</summary>
    public const float TitleSize = 48, HeadingSize = 24, BodySize = 16, SmallSize = 8;

    public const float ButtonWidth = 320, ButtonGap = 10;

    /// <summary>Side of an item cell for the mouse.</summary>
    public const float SlotSize = 40;

    /// <summary>What a finger hits well: 48 dp on a phone, where a unit is 0.75 dp.</summary>
    public const float FingerSize = 64;

    /// <summary>Free space at the window edges.</summary>
    private const float Margin = 8;

    public const uint Text = 0xfff2f2f2, TextDim = 0xffa6a6b3, Gold = 0xffffd140, Danger = 0xfff24033;

    private static readonly int SlotLayer = DelveAtlas.IndexOf("ui/slot");
    private static readonly int SlotSelectedLayer = DelveAtlas.IndexOf("ui/slot_selected");

    public static UiTheme CreateTheme() => new()
    {
        TextSize = BodySize,
        Text = Text,
        TextDim = TextDim,
        Accent = Gold,
        Shade = 0x8c000000,
        PanelSprite = DelveAtlas.IndexOf("ui/panel"),
        ButtonSprite = DelveAtlas.IndexOf("ui/button"),
        ButtonHoverSprite = DelveAtlas.IndexOf("ui/button_hover"),
    };

    /// <summary>Left edge of a button column in the middle of the window.</summary>
    public static float ColumnX(UiContext ui) => (ui.Width - ButtonWidth) * 0.5f;

    public static float ButtonHeight(UiContext ui) => ui.Touch ? FingerSize : 40;

    /// <summary>Top of the n-th button in a column that starts at <paramref name="top"/>.</summary>
    public static float RowY(UiContext ui, float top, int index) => top + index * (ButtonHeight(ui) + ButtonGap);

    /// <summary>Top of something at a part of the window height, or higher if it would not fit otherwise.</summary>
    public static float TopFor(UiContext ui, float part, float height) => Math.Min(ui.Height * part, ui.Height - height - Margin * 2);

    /// <summary>Top of a button column, like <see cref="TopFor"/>.</summary>
    public static float ColumnTop(UiContext ui, float part, int buttons) => TopFor(ui, part, RowY(ui, 0, buttons) - ButtonGap);

    /// <summary>Side of an item cell: as large as a finger needs, or what is left for nine columns and <paramref name="rows"/> rows.</summary>
    /// <param name="ui">Gives the window size.</param>
    /// <param name="besides">Width of everything else.</param>
    /// <param name="above">Height of everything else.</param>
    /// <param name="rows">Number of cells above each other.</param>
    public static float FitSlot(UiContext ui, float besides, float above, int rows)
    {
        if (!ui.Touch) return SlotSize;
        float room = Math.Min((ui.Width - Margin * 2 - besides) / Inventory.HotbarSize, (ui.Height - Margin * 2 - above) / rows);
        return Math.Clamp(MathF.Floor(room), SlotSize, FingerSize);
    }

    /// <summary>The colour with its alpha multiplied by <paramref name="alpha"/>.</summary>
    public static uint Fade(uint color, float alpha) =>
        (color & 0xffffff) | ((uint)MathF.Round((color >> 24) * Math.Clamp(alpha, 0f, 1f)) << 24);

    /// <summary>Text with a drop shadow one font pixel to the lower right.</summary>
    public static void Label(UiContext ui, ReadOnlySpan<char> text, float x, float y, float size = BodySize, uint color = Text)
    {
        ui.Text(text, x + size / 8, y + size / 8, size, Fade(color & 0xff000000, 0.6f));
        ui.Text(text, x, y, size, color);
    }

    /// <summary>Like <see cref="Label"/>; text that is wider than the window gets smaller.</summary>
    public static void LabelCentered(UiContext ui, ReadOnlySpan<char> text, float centerX, float y, float size = BodySize, uint color = Text)
    {
        float width = ui.MeasureText(text, size), room = ui.Width - Margin * 2;
        while (width > room && size > SmallSize)
        {
            size--; // In steps, because the font has only whole pixel sizes.
            width = ui.MeasureText(text, size);
        }

        Label(ui, text, centerX - width * 0.5f, y, size, color);
    }

    public static void Icon(UiContext ui, DelveContent content, ItemId item, float x, float y, float size)
    {
        if (item.IsNone || !content.HasItem(item))
        {
            return;
        }

        int layer = DelveAtlas.IndexOf(content.Item(item).Icon);
        if (layer >= 0)
        {
            ui.Sprite(layer, x, y, size, size);
        }
    }

    /// <summary>An item cell that takes clicks and shows the item name. True on a left click.</summary>
    public static bool Slot(UiContext ui, UiId id, DelveContent content, in ItemStack stack, float x, float y, float size, bool selected = false)
    {
        bool clicked = ui.Interact(id, x, y, size, size, out bool hovered);
        Cell(ui, content, in stack, x, y, size, selected, hovered);
        if (hovered && !stack.IsEmpty)
        {
            ui.Tooltip(content.Item(stack.Item).Name);
        }

        return clicked;
    }

    /// <summary>Draws an item cell: frame, icon, count and durability.</summary>
    public static void Cell(UiContext ui, DelveContent content, in ItemStack stack, float x, float y, float size, bool selected, bool hovered = false)
    {
        ui.NineSlice(selected ? SlotSelectedLayer : SlotLayer, x, y, size, size, 4);
        if (hovered)
        {
            ui.Rect(x + 2, y + 2, size - 4, size - 4, 0x1fffffff);
        }

        if (stack.IsEmpty)
        {
            return;
        }

        float pad = size * 0.15f;
        Icon(ui, content, stack.Item, x + pad, y + pad, size - pad * 2);
        if (stack.Count > 1)
        {
            string count = UiNumbers.Of(stack.Count);
            float text = ui.Touch ? BodySize : SmallSize, shadow = text / 8;
            float tx = x + size - ui.MeasureText(count, text) - 3;
            float ty = y + size - text - 2;
            ui.Text(count, tx + shadow, ty + shadow, text, 0xff000000);
            ui.Text(count, tx, ty, text, 0xffffffff);
        }

        ItemDef def = content.Item(stack.Item);
        if (def.Durability > 0 && stack.Durability >= 0 && stack.Durability < def.Durability)
        {
            float left = (float)stack.Durability / def.Durability;
            float bx = x + size * 0.12f, by = y + size - 5, bw = size * 0.76f;
            uint color = 0xff00001a | ((uint)((1 - left) * 255) << 16) | ((uint)(left * 255) << 8);
            ui.Rect(bx, by, bw, 3, 0xff000000);
            ui.Rect(bx, by, bw * left, 3, color);
        }
    }
}
