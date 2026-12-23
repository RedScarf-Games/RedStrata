using System;

namespace RedStrata.Platform.Mobile;

/// <summary>A desktop window that acts as a touch screen, with the left mouse button as one finger. For layout checks.</summary>
public static class TouchSimulation
{
    /// <summary>The returned windows implement <see cref="ITouchWindow"/> only: no desktop, display or lifecycle interfaces.</summary>
    public static Func<GameWindowOptions, IGameWindow> Wrap(
        Func<GameWindowOptions, IGameWindow> createWindow, float density, SafeInsets safeArea)
    {
        ArgumentNullException.ThrowIfNull(createWindow);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(density);
        return options => new SimulatedTouchWindow(createWindow(options), density, safeArea);
    }

    private sealed class SimulatedTouchWindow(IGameWindow window, float density, SafeInsets safeArea) : ITouchWindow
    {
        private readonly TouchFrame _touches = new();

        public int Width => window.Width;

        public int Height => window.Height;

        public bool CloseRequested => window.CloseRequested;

        public bool Focused => window.Focused;

        public bool MouseCaptured { get; set; } // Never passed on: the cursor is the finger.

        public (double X, double Y) MouseDelta => default;

        public (double X, double Y) MousePosition => default;

        public double WheelDelta => 0;

        public double TimeSeconds => window.TimeSeconds;

        public ReadOnlySpan<TouchPoint> Touches => _touches.Touches;

        public float Density => density;

        public SafeInsets SafeArea => safeArea;

        public float KeyboardInset => 0;

        public bool TextInputActive { get; set; }

        public void PumpEvents()
        {
            window.PumpEvents();
            _touches.Advance();
            bool down = window.IsMouseDown(MouseButton.Left);
            bool pressed = window.WasMousePressed(MouseButton.Left);
            (double x, double y) = window.MousePosition;
            if (_touches.Touches.IsEmpty)
            {
                if (down || pressed)
                {
                    Apply(TouchPhase.Began, x, y);
                }

                return;
            }

            TouchPhase phase = !window.Focused ? TouchPhase.Cancelled : !down || pressed ? TouchPhase.Ended : TouchPhase.Held;
            Apply(phase, x, y);
        }

        public void SwapBuffers() => window.SwapBuffers();

        public void SetTitle(string title) => window.SetTitle(title);

        public bool IsKeyDown(Key key) => window.IsKeyDown(key);

        public bool WasKeyPressed(Key key) => window.WasKeyPressed(key);

        public bool IsMouseDown(MouseButton button) => false;

        public bool WasMousePressed(MouseButton button) => false;

        public void ClaimTouch(int id) => _touches.Claim(id);

        public int ReadTypedChars(Span<char> output) => window.ReadTypedChars(output);

        public nint GetProcAddress(string name) => window.GetProcAddress(name);

        public void Dispose() => window.Dispose();

        private void Apply(TouchPhase phase, double x, double y) =>
            _touches.TryApply(new TouchEvent(0, phase, (float)x, (float)y), window.TimeSeconds);
    }
}
