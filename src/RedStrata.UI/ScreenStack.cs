using System;
using System.Collections.Generic;

namespace RedStrata.UI;

/// <summary>
/// Open screens. The top one gets the input; all are drawn, bottom first. Main thread only. Every frame: <see cref="UiContext.BeginFrame(Platform.IGameWindow, double)"/>,
/// <see cref="Update"/>, <see cref="Draw"/>, <see cref="UiContext.EndFrame"/>. Changes that screens make while they update or draw apply after
/// that; until then <see cref="Top"/> and the others tell the old state. A screen opened before <see cref="Draw"/> is drawn at once
/// but gets input from the next frame on, so the key or click that opened it does nothing in it. A game with an input map
/// tells it whether a screen is open after its last change of the stack in a frame, and before the first frame if it starts in a menu;
/// otherwise the mouse stays captured, or gets captured, for a frame.
/// </summary>
public sealed class ScreenStack
{
    private readonly List<IScreen> _screens = new();
    private readonly List<Change> _changes = new();

    /// <summary>Screens are running, or changes are being applied.</summary>
    private bool _busy;

    /// <summary>The stack changed in this frame, so its input is not for the top screen.</summary>
    private bool _fresh;

    private enum ChangeKind
    {
        Push,
        Pop,
        Replace,
        Clear,
    }

    private readonly record struct Change(ChangeKind Kind, IScreen? Screen = null);

    public IScreen? Top => _screens.Count == 0 ? null : _screens[^1];

    public int Count => _screens.Count;

    public bool IsOpen => _screens.Count != 0;

    /// <summary>Any open screen pauses the game.</summary>
    public bool PausesGame
    {
        get
        {
            foreach (IScreen screen in _screens)
            {
                if (screen.PausesGame)
                {
                    return true;
                }
            }

            return false;
        }
    }

    /// <summary>Opens a screen above the others.</summary>
    public void Push(IScreen s)
    {
        ArgumentNullException.ThrowIfNull(s);
        Make(new Change(ChangeKind.Push, s));
    }

    /// <summary>Closes the top screen, if there is one.</summary>
    public void Pop() => Make(new Change(ChangeKind.Pop));

    /// <summary>Closes the top screen, if there is one, and opens another in its place.</summary>
    public void Replace(IScreen s)
    {
        ArgumentNullException.ThrowIfNull(s);
        Make(new Change(ChangeKind.Replace, s));
    }

    /// <summary>Closes all screens, the top one first.</summary>
    public void Clear() => Make(new Change(ChangeKind.Clear));

    /// <summary>
    /// Updates the top screen. If Back was pressed and the screen did not change the stack itself, <see cref="IScreen.OnBack"/> decides whether
    /// it closes. An open screen uses Back up, so afterwards the game may open its pause menu if <see cref="UiContext.BackPressed"/> is still true.
    /// </summary>
    public void Update(UiContext ui, double dt)
    {
        ArgumentNullException.ThrowIfNull(ui);
        bool opened = _fresh;
        _fresh = false;
        if (Top is not { } top)
        {
            return;
        }

        if (opened)
        {
            // The game changed the stack in this frame. The key or click that made it do so is not for the new screen, and a field of another
            // screen may have the same id.
            ui.ReleaseFocus();
            ui.DropInput();
        }

        _busy = true;
        try
        {
            top.Update(ui, dt);
            if (ui.TakeBack() && _changes.Count == 0 && top.OnBack() && !_changes.Exists(static c => c.Kind != ChangeKind.Push))
            {
                _changes.Insert(0, new Change(ChangeKind.Pop)); // Before a screen that OnBack opened.
            }
        }
        finally
        {
            _busy = false;
        }

        ApplyAfterScreens(ui);
    }

    public void Draw(UiContext ui)
    {
        ArgumentNullException.ThrowIfNull(ui);
        _busy = true;
        try
        {
            for (int i = 0; i < _screens.Count; i++)
            {
                ui.InputEnabled = i == _screens.Count - 1 && !_fresh;
                _screens[i].Draw(ui);
                ui.ResetClip();
            }
        }
        finally
        {
            ui.InputEnabled = true;
            _busy = false;
        }

        ApplyAfterScreens(ui);
        _fresh = false; // The next frame has new input.
    }

    private void Make(Change change)
    {
        _changes.Add(change);
        if (!_busy)
        {
            Apply();
        }
    }

    private void ApplyAfterScreens(UiContext ui)
    {
        if (_changes.Count != 0)
        {
            Apply();
            ui.ReleaseFocus();
        }
    }

    private void Apply()
    {
        _busy = true;
        _fresh = true;
        try
        {
            // OnClosed may add more changes.
            for (int i = 0; i < _changes.Count; i++)
            {
                Change change = _changes[i];
                int closed = change.Kind switch
                {
                    ChangeKind.Push => 0,
                    ChangeKind.Clear => _screens.Count,
                    _ => Math.Min(1, _screens.Count),
                };
                for (int n = 0; n < closed; n++)
                {
                    IScreen top = _screens[^1];
                    _screens.RemoveAt(_screens.Count - 1);
                    top.OnClosed();
                }

                if (change.Screen is { } opened)
                {
                    _screens.Add(opened);
                }
            }
        }
        finally
        {
            _changes.Clear();
            _busy = false;
        }
    }
}
