using System;
using Android.Content;
using Android.Runtime;
using Android.Text;
using Android.Views;
using Android.Views.InputMethods;
using Java.Lang;
using RedStrata.Platform.Mobile;

namespace RedStrata.Platform.Android;

/// <summary>The surface the game draws to. It passes surfaces, touches and typed text on to the session. UI thread only.</summary>
internal sealed class GameView : SurfaceView, ISurfaceHolderCallback
{
    private static readonly TimeSpan SurfaceTimeout = TimeSpan.FromSeconds(2);

    private readonly Func<TimeSpan, TimeSpan> _wait;
    private readonly MobileSession _session;
    private readonly Action _sizeChanged;
    private readonly int _maxSurfaceHeight;
    private nint _nativeWindow;

    public GameView(Context context, MobileSession session, int maxSurfaceHeight, Action sizeChanged, Func<TimeSpan, TimeSpan> wait)
        : base(context)
    {
        _session = session;
        _maxSurfaceHeight = maxSurfaceHeight;
        _sizeChanged = sizeChanged;
        _wait = wait;
        Focusable = true;
        FocusableInTouchMode = true;
        Holder!.AddCallback(this);
    }

    /// <summary>Surface pixels per view pixel, below 1 when the surface height is limited.</summary>
    public float Scale { get; private set; } = 1;

    /// <summary>The game wants text, so the system may show its keyboard.</summary>
    public bool WantsText { get; set; }

    public void SurfaceCreated(ISurfaceHolder holder)
    {
        // SurfaceChanged always follows and knows the size.
    }

    public void SurfaceChanged(ISurfaceHolder holder, [GeneratedEnum] global::Android.Graphics.Format format, int width, int height)
    {
        nint window = Native.ANativeWindow_fromSurface(JNIEnv.Handle, holder.Surface!.Handle);
        if (window == 0)
        {
            return;
        }

        if (window == _nativeWindow)
        {
            Native.ANativeWindow_release(window); // One reference is enough.
        }
        else
        {
            ReleaseWindow();
            _nativeWindow = window;
        }

        _sizeChanged();
        _session.SurfaceAvailable(window);
    }

    public void SurfaceDestroyed(ISurfaceHolder holder) => ReleaseWindow();

    protected override void OnSizeChanged(int w, int h, int oldw, int oldh)
    {
        base.OnSizeChanged(w, h, oldw, oldh);
        if (w <= 0 || h <= 0)
        {
            return;
        }

        if (h > _maxSurfaceHeight)
        {
            Scale = (float)_maxSurfaceHeight / h;
            Holder!.SetFixedSize((int)MathF.Round(w * Scale), _maxSurfaceHeight);
        }
        else
        {
            Scale = 1;
            Holder!.SetSizeFromLayout();
        }

        _sizeChanged();
    }

    public override bool OnTouchEvent(MotionEvent? e)
    {
        if (e is null)
        {
            return false;
        }

        switch (e.ActionMasked)
        {
            case MotionEventActions.Down:
            case MotionEventActions.PointerDown:
                Send(e, e.ActionIndex, TouchPhase.Began);
                break;
            case MotionEventActions.Up:
            case MotionEventActions.PointerUp:
                bool cancelled = OperatingSystem.IsAndroidVersionAtLeast(33) && (e.Flags & (MotionEventFlags)0x20) != 0; // FLAG_CANCELED, not in the binding.
                Send(e, e.ActionIndex, cancelled ? TouchPhase.Cancelled : TouchPhase.Ended);
                break;
            case MotionEventActions.Move:
            case MotionEventActions.Cancel:
                TouchPhase phase = e.ActionMasked == MotionEventActions.Move ? TouchPhase.Held : TouchPhase.Cancelled;
                for (int i = 0; i < e.PointerCount; i++)
                {
                    Send(e, i, phase);
                }

                break;
        }

        return true;
    }

    public override bool OnKeyPreIme([GeneratedEnum] Keycode keyCode, KeyEvent? e)
    {
        // Before API 30 this Back is the only sign that the user closes the keyboard.
        if (!OperatingSystem.IsAndroidVersionAtLeast(30) && keyCode == Keycode.Back && WantsText && e?.Action == KeyEventActions.Up)
        {
            WantsText = false;
            _session.KeyboardClosed();
        }

        return base.OnKeyPreIme(keyCode, e);
    }

    public override bool OnCheckIsTextEditor() => WantsText;

    public override IInputConnection? OnCreateInputConnection(EditorInfo? outAttrs)
    {
        if (!WantsText || outAttrs is null)
        {
            return null;
        }

        // A visible password field gets no suggestions and no composing text from most keyboards.
        outAttrs.InputType = InputTypes.ClassText | InputTypes.TextVariationVisiblePassword | InputTypes.TextFlagNoSuggestions;
        outAttrs.ImeOptions = (ImeFlags)ImeAction.Done | ImeFlags.NoExtractUi | ImeFlags.NoFullscreen;
        return new Connection(this, _session);
    }

    private void Send(MotionEvent e, int index, TouchPhase phase) =>
        _session.Touch(new TouchEvent(e.GetPointerId(index), phase, e.GetX(index) * Scale, e.GetY(index) * Scale));

    private void ReleaseWindow()
    {
        if (_nativeWindow == 0)
        {
            return;
        }

        // The surface holds its own reference, so this one goes even at the time limit.
        _session.SurfaceLost(_wait(SurfaceTimeout));
        Native.ANativeWindow_release(_nativeWindow);
        _nativeWindow = 0;
    }

    private sealed class Connection(GameView view, MobileSession session) : BaseInputConnection(view, false)
    {
        private const int MaxDelete = 256;

        private int _composing;

        public override bool CommitText(ICharSequence? text, int newCursorPosition)
        {
            Replace(text);
            _composing = 0;
            return true;
        }

        public override bool SetComposingText(ICharSequence? text, int newCursorPosition)
        {
            _composing = Replace(text);
            return true;
        }

        public override bool FinishComposingText()
        {
            _composing = 0;
            return true;
        }

        public override bool DeleteSurroundingText(int beforeLength, int afterLength)
        {
            Delete(beforeLength);
            return true;
        }

        public override bool PerformEditorAction([GeneratedEnum] ImeAction actionCode)
        {
            session.Text("\r");
            return true;
        }

        private int Replace(ICharSequence? text)
        {
            Delete(_composing);
            string value = text?.ToString() ?? "";
            session.Text(value);
            return System.Math.Min(value.Length, MaxDelete);
        }

        private void Delete(int count)
        {
            for (int i = 0; i < System.Math.Min(count, MaxDelete); i++)
            {
                session.Text("\b");
            }
        }
    }
}
