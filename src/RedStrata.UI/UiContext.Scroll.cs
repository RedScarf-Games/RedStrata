using System;

namespace RedStrata.UI;

public sealed partial class UiContext
{
    private const int MaxScrollAreas = 8;

    /// <summary>Units per wheel notch.</summary>
    private const float WheelStep = 60;
    private const float ScrollBarWidth = 3;

    private readonly ScrollState[] _scrolls = new ScrollState[MaxScrollAreas];
    private long _frame = 1; // State 0 is that of no frame.

    /// <summary>Index of the open scroll area, or -1.</summary>
    private int _scrollOpen = -1;
    private Area _scrollFrame;

    /// <summary>The visible part of <see cref="_scrollFrame"/>.</summary>
    private Area _scrollArea;
    private float _scrollContent;

    /// <summary>The clip around the open scroll area.</summary>
    private bool _outerClipping;
    private Area _outerClip;

    private struct ScrollState
    {
        public UiId Id;
        public float Offset;

        /// <summary>The last frame that had this area.</summary>
        public long Frame;
    }

    /// <summary>
    /// Starts an area with content that may be higher than the area, until <see cref="EndScroll"/>. Returns how far it is scrolled: draw the
    /// content at y minus that. The wheel over the area and a dragged finger scroll it. Widgets inside are drawn and get the pointer only within
    /// the area. The position is kept while the area is there in every frame. At most 8 areas in a frame, not inside each other.
    /// </summary>
    /// <param name="id">Name of the area, different from those of the widgets.</param>
    /// <param name="x">Left edge.</param>
    /// <param name="y">Upper edge.</param>
    /// <param name="w">Width. The bar that shows the position covers the last 3 units.</param>
    /// <param name="h">Height that is visible.</param>
    /// <param name="contentHeight">Height of everything inside.</param>
    /// <exception cref="InvalidOperationException">Another scroll area is open, or there are too many.</exception>
    public float BeginScroll(UiId id, float x, float y, float w, float h, float contentHeight)
    {
        if (_scrollOpen >= 0)
        {
            throw new InvalidOperationException("A scroll area cannot be inside another one. Call EndScroll first.");
        }

        int index = FindScroll(id);
        ref ScrollState state = ref _scrolls[index];
        float hidden = contentHeight - h;
        hidden = hidden > 0 && float.IsFinite(hidden) ? hidden : 0;
        Area area = Area.Of(x, y, w, h);
        if (InputEnabled && _finger == Finger.Dragging && _dragged == default && hidden > 0)
        {
            (float X, float Y) start = ((_touchStart.X - _frameArea.Left) / Scale, (_touchStart.Y - _frameArea.Top) / Scale);
            if (area.Contains(start) && (!_clipping || _clip.Contains(start)))
            {
                _dragged = id;
            }
        }

        float offset = state.Offset;
        if (InputEnabled && _dragged == id)
        {
            offset -= _touchMove / Scale;
        }
        else if (Wheel != 0 && hidden > 0 && IsHovered(x, y, w, h))
        {
            offset -= _wheel * WheelStep;
            _wheel = 0;
        }

        state.Offset = float.IsFinite(offset) ? Math.Clamp(offset, 0, hidden) : 0;
        (_outerClipping, _outerClip) = (_clipping, _clip);
        _scrollArea = _clipping ? area.Cut(_clip) : area;
        _scrollContent = contentHeight;
        SetClip(true, _scrollArea);
        _scrollOpen = index;
        _scrollFrame = area;
        return state.Offset;
    }

    /// <summary>Ends <see cref="BeginScroll"/>. Without one it does nothing.</summary>
    public void EndScroll()
    {
        if (_scrollOpen < 0)
        {
            return;
        }

        SetClip(true, _scrollArea);
        float h = _scrollFrame.Bottom - _scrollFrame.Top;
        if (_scrollContent > h && h > 0)
        {
            float bar = Math.Max(h * h / _scrollContent, Math.Min(16, h));
            float part = _scrolls[_scrollOpen].Offset / (_scrollContent - h);
            Rect(_scrollFrame.Right - ScrollBarWidth, _scrollFrame.Top + (part * (h - bar)), ScrollBarWidth, bar, Theme.TextDim);
        }

        _scrollOpen = -1;
        SetClip(_outerClipping, _outerClip);
    }

    /// <summary>Ends every clip, also that of a scroll area that was left open.</summary>
    internal void ResetClip()
    {
        _scrollOpen = -1;
        SetClip(false, default);
    }

    /// <summary>Place of the area in <see cref="_scrolls"/>, new and at the top if the previous frame did not have it.</summary>
    private int FindScroll(UiId id)
    {
        int free = -1;
        for (int i = 0; i < _scrolls.Length; i++)
        {
            ref ScrollState state = ref _scrolls[i];
            // One that this frame has already is that of a screen below with the same name.
            if (state.Frame == _frame - 1 && state.Id == id)
            {
                state.Frame = _frame;
                return i;
            }

            if (state.Frame < _frame - 1 && free < 0)
            {
                free = i;
            }
        }

        if (free < 0)
        {
            throw new InvalidOperationException($"More than {MaxScrollAreas} scroll areas.");
        }

        _scrolls[free] = new ScrollState { Id = id, Frame = _frame };
        return free;
    }
}
