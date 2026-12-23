using System;
using Delve.Game;
using RedStrata.UI;

namespace Delve;

/// <summary>Cached number strings so per-frame UI text does not allocate.</summary>
internal static class UiNumbers
{
    private static readonly string[] Plain = Build(false);
    private static readonly string[] Times = Build(true);

    /// <summary>Returns the decimal text of <paramref name="n"/> (cached for 0..999).</summary>
    public static string Of(int n) => n >= 0 && n < Plain.Length ? Plain[n] : n.ToString();

    /// <summary>Returns "x" followed by <paramref name="n"/> (cached for 0..999).</summary>
    public static string TimesOf(int n) => n >= 0 && n < Times.Length ? Times[n] : "x" + n.ToString();

    private static string[] Build(bool prefix)
    {
        var a = new string[1000];
        for (int i = 0; i < a.Length; i++)
        {
            a[i] = prefix ? "x" + i.ToString() : i.ToString();
        }

        return a;
    }
}

/// <summary>Scrollable recipe list shown next to the inventory grid.</summary>
internal sealed class CraftingPanel
{
    private const string NeedsWorkbench = "Needs a workbench";

    private readonly DelveGame _game;

    public CraftingPanel(DelveGame game)
    {
        _game = game ?? throw new ArgumentNullException(nameof(game));
    }

    /// <summary>Draws the list inside the given rectangle. A click makes one, Shift or a resting finger as many as possible.</summary>
    public void Draw(UiContext ui, float x, float y, float w, float h)
    {
        CraftStation station = _game.OpenStation ?? CraftStation.Hand;
        bool touch = ui.Touch;
        float rowH = touch ? 56 : 36, font = touch ? DelveUi.BodySize : DelveUi.SmallSize, small = touch ? 20 : 14;
        float listW = w - 6; // Beside it is the bar that shows the position.
        ReadOnlySpan<Recipe> recipes = DelveRecipes.Craft;
        Inventory inv = _game.Inventory;

        float top = y - ui.BeginScroll("recipes", x, y, w, h, recipes.Length * rowH - 2);
        for (int index = 0; index < recipes.Length; index++)
        {
            float ry = top + index * rowH;
            if (ry + rowH <= y || ry >= y + h)
            {
                continue;
            }

            Recipe r = recipes[index];
            bool available = Crafting.StationAvailable(r, station);
            bool craftable = available && Crafting.CanCraft(inv, r, station);
            bool clicked = ui.Interact(new UiId("recipe", index), x, ry, listW, rowH - 2, out bool hover);
            ui.Rect(x, ry, listW, rowH - 2, hover ? 0xe61a1429 : 0xa61a1429);

            float iconSize = touch ? 40 : 28;
            DelveUi.Icon(ui, _game.Content, r.Output, x + 3, ry + (rowH - 2 - iconSize) * 0.5f, iconSize);
            ItemDef outDef = _game.Content.Item(r.Output);
            float tx = x + iconSize + 8;
            float textY = touch ? 6 : 3;
            float nameAlpha = available ? 1f : 0.45f;
            DelveUi.Label(ui, outDef.Name, tx, ry + textY, font, DelveUi.Fade(0xffffffff, nameAlpha));
            if (r.OutputCount > 1)
            {
                float nw = ui.MeasureText(outDef.Name, font);
                DelveUi.Label(ui, UiNumbers.TimesOf(r.OutputCount), tx + nw + 4, ry + textY, font, DelveUi.Fade(0xffffd94d, nameAlpha));
            }

            float ix = tx;
            float iy = ry + textY + 2 + font + (touch ? 4 : 0);
            RecipeInput[] inputs = r.Inputs;
            for (int k = 0; k < inputs.Length; k++)
            {
                RecipeInput inp = inputs[k];
                bool have = inv.CountOf(inp.Item) >= inp.Count;
                DelveUi.Icon(ui, _game.Content, inp.Item, ix, iy, small);
                string cnt = UiNumbers.Of(inp.Count);
                float cw = ui.MeasureText(cnt, font);
                DelveUi.Label(ui, cnt, ix + small + 1, iy + (small - font) * 0.5f, font, DelveUi.Fade(have ? DelveUi.Text : 0xffff4033, nameAlpha));
                ix += small + cw + 6;
            }

            if (!available)
            {
                ui.Rect(x, ry, listW, rowH - 2, 0x66000000);
                if (touch)
                {
                    DelveUi.Label(ui, "Workbench", x + listW - ui.MeasureText("Workbench", 12) - 6, iy + 4, 12, DelveUi.Gold); // No tooltip there.
                }
            }
            else if (!craftable)
            {
                ui.Rect(x, ry, listW, rowH - 2, 0x33000000);
            }

            if (hover)
            {
                ui.Tooltip(available ? outDef.Name : NeedsWorkbench);
            }

            bool all = touch && ui.RightClicked(x, ry, listW, rowH - 2);
            if ((clicked || all) && craftable)
            {
                int times = all || ui.Shift ? Crafting.MaxCraftable(inv, r) : 1;
                if (times > 0)
                {
                    _game.Craft(r, times);
                }
            }
        }

        ui.EndScroll();
    }
}
