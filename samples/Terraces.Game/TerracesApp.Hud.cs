using System;
using System.Globalization;
using RedStrata.UI;

namespace Terraces;

// The HUD: the tools at the bottom, what belongs to the tool above them, undo and the view on the right.
public partial class TerracesApp
{
    private const float ButtonHeight = 56, LabelWidth = 72, Gap = 8;
    private float _buttonWidth;

    private void DrawHud()
    {
        string height = _height is { } h ? h.Metres.ToString("0.00", CultureInfo.InvariantCulture) + " m" : "-";
        string depth = _depth < Water.Visible ? "" : "  Water " + (_depth / (double)Water.Metre).ToString("0.00", CultureInfo.InvariantCulture) + " m";
        _ui.Text("Height " + height + depth, 16, 12, 20);
        if (!_ui.Touch) _ui.Text("LMB tool  MMB or WASD move  RMB or Q E turn  1-6 tool  - = choose  R turn building  Z undo  V view  Esc menu", 16, 40, 14);
        if (_tool == Tool.Build && _refusal != Refusal.None) _ui.TextCentered(Reason(_refusal), _ui.Width / 2, 72, 22, 0xFFFFC0A8);

        if (_remote?.World.CloseReason is { } reason) _ui.TextCentered(reason, _ui.Width / 2, 100, 22, 0xFFFFC0A8);

        Input.Touch.BeginReserve();
        if (_paused)
        {
            DrawMenu();
            return;
        }

        // Three groups. On a wide screen they are in one or two rows, on a phone held upright in three.
        _buttonWidth = Math.Min(76, (_ui.Width - (7 * Gap)) / 6);
        float row = ButtonHeight + Gap, y = _ui.Height - row, x = Gap;
        float tools = WidthOf(6), options = WidthOf(_tool == Tool.Build ? 3 : 2) + LabelWidth, right = WidthOf(2);
        Reserve(x, y, tools);
        ToolButton(Tool.Dig, "Dig", ref x, y);
        ToolButton(Tool.Raise, "Raise", ref x, y);
        ToolButton(Tool.Road, "Road", ref x, y);
        ToolButton(Tool.Build, "Build", ref x, y);
        if (_village.HasWater) ToolButton(Tool.Water, "Water", ref x, y);
        ToolButton(Tool.Remove, "Remove", ref x, y);

        x = Gap;
        Reserve(x, y - row, options);
        string option = _tool == Tool.Build ? BuildingKind.All[_kind].Name : _tool == Tool.Water ? _source.ToString() : BrushSize + " m";
        bool choice = _tool is Tool.Build or Tool.Water;
        if (Button("smaller", choice ? "<" : "-", ref x, y - row)) Resize(-1);
        _ui.TextCentered(option, x + ((LabelWidth - Gap) / 2), y - row + 18, 20);
        x += LabelWidth;
        if (Button("larger", choice ? ">" : "+", ref x, y - row)) Resize(1);
        if (_tool == Tool.Build && Button("turn", "Turn", ref x, y - row)) _turns = (_turns + 1) % 4;

        x = _ui.Width - right;
        if (x < tools + Gap) y -= x < options + Gap ? 2 * row : row;
        Reserve(x, y, right);
        if (Button("undo", "Undo", ref x, y, enabled: _village.CanUndo)) _village.Undo();
        if (Button("view", _camera.Orthographic ? "3D" : "Flat", ref x, y)) SwitchView();
        Input.Touch.Draw(Hud);
    }

    private static string Reason(Refusal refusal) => refusal switch
    {
        Refusal.Building => "Another building is in the way",
        Refusal.Road => "A road is in the way",
        Refusal.Water => "There is water here",
        Refusal.Steep => "The ground is too steep",
        _ => "There is no land to build on",
    };

    private float WidthOf(int buttons) => buttons * (_buttonWidth + Gap);

    private void ToolButton(Tool tool, string label, ref float x, float y)
    {
        if (Button(label, label, ref x, y, active: _tool == tool)) Choose(tool);
    }

    /// <summary>A button of the row; <paramref name="x"/> moves on to the next one.</summary>
    private bool Button(string id, string label, ref float x, float y, bool active = false, bool enabled = true)
    {
        bool clicked = _ui.Button(id, label, x, y, _buttonWidth, ButtonHeight, primary: active, enabled: enabled);
        x += _buttonWidth + Gap;
        return clicked;
    }

    /// <summary>Keeps the pointer of the tool out of a row of buttons.</summary>
    private void Reserve(float x, float y, float w)
    {
        (float left, float top, float width, float height) = _ui.ToPixels(x, y, w - Gap, ButtonHeight);
        Input.Touch.Reserve(left, top, width, height);
    }

    private void DrawMenu()
    {
        const float w = 280, h = 64, row = h + 16;
        float x = (_ui.Width - w) / 2, y = (_ui.Height / 2) - h - 8;
        _ui.Shade();
        if (_ui.Button("continue", "Continue", x, y, w, h, primary: true)) Pause(false);
        if (_ui.Button("quit", _world is null ? "Leave the server" : "Save and quit", x, y + row, w, h)) Quit();
        if (_world is not null && _ui.Button("shape", _smooth ? "Land with steps" : "Land with slopes", x, y + (2 * row), w, h))
        {
            _reshape = true; // Before the next frame, because this one still draws the land.
            Pause(false);
        }
    }
}
