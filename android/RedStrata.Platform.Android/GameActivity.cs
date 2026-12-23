using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Hardware.Display;
using Android.Media;
using Android.OS;
using Android.Runtime;
using Android.Views;
using Android.Views.InputMethods;
using Android.Window;
using RedStrata.Core.Diagnostics;
using RedStrata.Platform.Mobile;
using AndroidProcess = Android.OS.Process;
using AndroidThreadPriority = Android.OS.ThreadPriority;

namespace RedStrata.Platform.Android;

/// <summary>
/// A full screen activity that runs a game on its own thread. A game derives from it, adds its <c>[Activity]</c> attribute and implements
/// <see cref="RunGame"/>. The attribute must list every configuration change, or the system restarts the activity.
/// </summary>
/// <remarks>
/// In a debuggable build the intent extra <c>args</c> holds the launch arguments, separated by spaces. The exit code of the last run is in
/// <c>files/exit-code.txt</c>.
/// </remarks>
public abstract class GameActivity : Activity
{
#if RS_DIAGNOSTICS
    private const int MaxArgumentChars = 4096;
#endif
    private const string ExitCodeFile = "exit-code.txt";

    // For all waits of one pause, stop and destroy sequence together; the system reports a UI thread that is blocked for 5 s.
    private const long WaitBudgetMilliseconds = 4000;

    // How long a new activity waits for the game of an earlier one in the same process.
    private const long PreviousGameMilliseconds = 15000;

    // One game per process: a relaunch can create the next activity while the game of the last one still saves.
    private static readonly SemaphoreSlim RunningGame = new(1, 1);

    private readonly List<AudioTrackOutput> _audio = new(); // Guarded by itself.
    private readonly LogcatSink _logcat = new();
    private ILogSink _log = null!; // Set in OnCreate.
    private MobileSession? _session;
    private EglSurface? _surface;
    private GameView? _view;
    private Listeners? _listeners;
    private AudioFocusRequestClass? _focusRequest;
    private SafeInsets _cutout;
    private int _keyboard;
    private long _waitDeadline; // 0 until the first wait of a sequence.
    private bool _resumed;
    private bool _audioFocusLost;
    private volatile bool _destroyed;
    private int _resumes;
    private volatile string? _errorTitle;
    private volatile string? _errorText;

    /// <summary>The changes of the configuration that the activity of a game handles itself instead of being created anew.</summary>
    protected const ConfigChanges HandledChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.SmallestScreenSize
        | ConfigChanges.ScreenLayout | ConfigChanges.Density | ConfigChanges.Keyboard | ConfigChanges.KeyboardHidden | ConfigChanges.Navigation
        | ConfigChanges.UiMode | ConfigChanges.FontScale | ConfigChanges.Locale | ConfigChanges.LayoutDirection | ConfigChanges.ColorMode;

    /// <summary>Runs on the game thread and returns the exit code of <c>GameApp.Run</c>.</summary>
    protected abstract int RunGame(GamePlatform platform, string[] args);

    /// <summary>Larger screens are drawn at this height and scaled by the display.</summary>
    protected virtual int MaxSurfaceHeight => 1080;

#if RS_DIAGNOSTICS
    /// <summary>Lets the measurements of a debuggable build, if they were asked for, read the state of the app's world.</summary>
    protected void Measure(Func<FrameState> state)
    {
        if (_surface?.Probe is { } probe)
        {
            probe.State = state;
        }
    }

    /// <summary>
    /// Calls <paramref name="frame"/> on the game thread after each frame is drawn, before it is shown. It may send touches and keys to the session.
    /// </summary>
    protected void Drive(Action<MobileSession> frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        _surface!.FrameDrawn = () => frame(_session!);
    }

    /// <summary>The OpenGL context is destroyed at the end of the current frame and a new one is made.</summary>
    protected void LoseContext() => _surface!.ContextLossRequested = true;
#endif

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        Window!.AddFlags(WindowManagerFlags.KeepScreenOn | WindowManagerFlags.Fullscreen);
        WindowManagerLayoutParams attributes = Window.Attributes!;
        attributes.LayoutInDisplayCutoutMode = LayoutInDisplayCutoutMode.ShortEdges;
        Window.Attributes = attributes;
        VolumeControlStream = global::Android.Media.Stream.Music;

        // logcat is off on some devices, so the activity keeps a file beside the game.log of the game.
        _log = new FanOutLogSink(_logcat, new FileLogSink(Path.Combine(FilesDir!.AbsolutePath, "logs", "android.log"), LogLevel.Info));
        _surface = new EglSurface(_log);
        _session = new MobileSession(_surface, _log);
#if RS_DIAGNOSTICS
        if (Debuggable && Intent?.HasExtra("diagnostics") == true)
        {
            _surface.Probe = new FrameProbe(_log);
        }
#endif

        _view = new GameView(this, _session, MaxSurfaceHeight, UpdateMetrics, SurfaceWait);
        _listeners = new Listeners(this);
        _view.SetOnApplyWindowInsetsListener(_listeners);
        SetContentView(_view);
        _view.RequestFocus();
        HideSystemBars();

        _session.TextInputChanged += active => _view.Post(() => ShowKeyboard(active));
        ((DisplayManager?)GetSystemService(DisplayService))?.RegisterDisplayListener(_listeners, null);
        if (OperatingSystem.IsAndroidVersionAtLeast(29) && GetSystemService(PowerService) is PowerManager power)
        {
            power.AddThermalStatusListener(_listeners);
            _session.Thermal((ThermalLevel)Math.Clamp((int)power.CurrentThermalStatus, 0, (int)ThermalLevel.Critical));
        }

        if (OperatingSystem.IsAndroidVersionAtLeast(33))
        {
            OnBackInvokedDispatcher.RegisterOnBackInvokedCallback(0, _listeners);
        }

        LogLastExit();
        StartGame();
    }

    protected override void OnResume()
    {
        base.OnResume();
        _resumed = true;
        _resumes++;
        _waitDeadline = 0;
        _audioFocusLost = false;
        RequestAudioFocus();
        ApplyAudioState();
        _session!.Resume();
        _log.Write(LogLevel.Info, "Activity", "Resumed.", null);
    }

    protected override void OnPause()
    {
        _resumed = false;
        _waitDeadline = 0;
        _session!.Suspend();
        TimeSuspension(_session);
        ApplyAudioState();
        AbandonAudioFocus();
        base.OnPause();
    }

    protected override void OnStop()
    {
        if (!_session!.WaitSuspended(Remaining(TimeSpan.MaxValue)))
        {
            _log.Write(LogLevel.Warning, "Activity", "The game did not finish saving in time.", null);
        }

        base.OnStop();

        // Runs when the UI thread is free again, so a destroy that comes later has a budget of its own.
        new Handler(Looper.MainLooper!).Post(() => _waitDeadline = 0);
    }

    protected override void OnDestroy()
    {
        _destroyed = true;
        ((DisplayManager?)GetSystemService(DisplayService))?.UnregisterDisplayListener(_listeners);
        if (OperatingSystem.IsAndroidVersionAtLeast(29) && GetSystemService(PowerService) is PowerManager power)
        {
            power.RemoveThermalStatusListener(_listeners!);
        }

        _session!.Close();
        if (!_session.WaitEnded(Remaining(TimeSpan.MaxValue)))
        {
            _log.Write(LogLevel.Warning, "Activity", "The game did not end in time.", null);
        }

        base.OnDestroy();
    }

    public override void OnWindowFocusChanged(bool hasFocus)
    {
        base.OnWindowFocusChanged(hasFocus);
        _session?.Focus(hasFocus);
        if (hasFocus)
        {
            HideSystemBars();
        }
    }

    public override void OnTrimMemory([GeneratedEnum] TrimMemory level)
    {
        base.OnTrimMemory(level);

        // 10 and 15 are sent to a running game, 60 and 80 to one that is far back in the list. 20 and 40 only say that it is hidden.
        int value = (int)level;
        if (value is 10 or 15 or 60 or 80)
        {
            _session?.MemoryLow(value is 15 or 80);
        }
    }

    public override void OnLowMemory()
    {
        base.OnLowMemory();
        _session?.MemoryLow(true);
    }

    public override bool DispatchKeyEvent(KeyEvent? e)
    {
        if (e is null || _session is null)
        {
            return base.DispatchKeyEvent(e);
        }

        bool down = e.Action == KeyEventActions.Down;
        if (e.KeyCode == Keycode.Back)
        {
            // From API 33 on the back callback reports it.
            if (!OperatingSystem.IsAndroidVersionAtLeast(33))
            {
                _session.Key(Key.Escape, down);
                return true;
            }

            return base.DispatchKeyEvent(e);
        }

        Key key = KeyMap.Map(e.KeyCode);
        if (key != Key.None)
        {
            _session.Key(key, down);
        }

        if (down)
        {
            int c = e.UnicodeChar;
            if (e.KeyCode == Keycode.Del)
            {
                _session.Text("\b");
            }
            else if (e.KeyCode == Keycode.Enter)
            {
                _session.Text("\r");
            }
            else if (c is >= ' ' and <= char.MaxValue)
            {
                _session.Text([(char)c]);
            }
        }

        return key != Key.None || base.DispatchKeyEvent(e);
    }

    /// <summary>How long the next wait on the UI thread may take.</summary>
    private TimeSpan Remaining(TimeSpan most)
    {
        long now = System.Environment.TickCount64;
        if (_waitDeadline == 0)
        {
            _waitDeadline = now + WaitBudgetMilliseconds;
        }

        var left = TimeSpan.FromMilliseconds(Math.Max(0, _waitDeadline - now));
        return left < most ? left : most;
    }

    /// <summary>A surface that goes away while the activity stays resumed is a sequence of its own.</summary>
    private TimeSpan SurfaceWait(TimeSpan most)
    {
        if (_resumed)
        {
            _waitDeadline = 0;
        }

        return Remaining(most);
    }

    /// <summary>Logs how long the game took to save, without holding up the UI thread.</summary>
    private void TimeSuspension(MobileSession session)
    {
        long start = System.Environment.TickCount64;
        ILogSink log = _log;
        int resumes = _resumes;
        ThreadPool.QueueUserWorkItem(_ =>
        {
            bool done = session.WaitSuspended(TimeSpan.FromSeconds(10));
            long taken = System.Environment.TickCount64 - start;
            string text = done ? $"Paused; the game was suspended after {taken} ms."
                : Volatile.Read(ref _resumes) != resumes ? $"Resumed after {taken} ms, before the game was suspended."
                : "Paused; the game did not suspend within 10 s.";
            log.Write(LogLevel.Info, "Activity", text, null);
        });
    }

    private void Back()
    {
        _session!.Key(Key.Escape, true);
        _session.Key(Key.Escape, false);
    }

    private void StartGame()
    {
        GamePlatform platform = AndroidPlatform.Create(this, _session!, _logcat, _log, CreateAudio, (title, text) =>
        {
            _errorTitle = title;
            _errorText = text;
        });
#if RS_DIAGNOSTICS
        string[] args = LaunchArguments();
#else
        string[] args = [];
#endif
        string exitCode = Path.Combine(platform.DataDirectory, ExitCodeFile);
        MobileSession session = _session!;
        var thread = new Thread(
            () =>
            {
                AndroidProcess.SetThreadPriority(AndroidThreadPriority.Display);
                if (!WaitForPreviousGame())
                {
                    session.NotifyEnded();
                    if (!_destroyed)
                    {
                        _log.Write(LogLevel.Error, "Activity", "The earlier game of this process did not end; this one does not start.", null);
                        RunOnUiThread(() => End(1));
                    }

                    return;
                }

                int code = 1;
                try
                {
                    File.Delete(exitCode);
                    code = RunGame(platform, args);
                }
                catch (Exception e)
                {
                    _log.Write(LogLevel.Error, "Activity", "The game ended with an exception.", e);
                }
                finally
                {
                    session.NotifyEnded();
                }

                _log.Write(LogLevel.Info, "Activity", $"The game ended with code {code}.", null);
                try
                {
                    File.WriteAllText(exitCode, code.ToString(CultureInfo.InvariantCulture));
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    _log.Write(LogLevel.Warning, "Activity", "The exit code could not be written.", e);
                }
                finally
                {
                    RunningGame.Release();
                }

                RunOnUiThread(() => End(code));
            },
            8 << 20)
        {
            Name = "Game",
        };
        thread.Start();
    }

    /// <summary>Game thread. False if this activity went away first, or the earlier game does not end.</summary>
    private bool WaitForPreviousGame()
    {
        long deadline = System.Environment.TickCount64 + PreviousGameMilliseconds;
        bool waited = false;
        while (!_destroyed && System.Environment.TickCount64 < deadline)
        {
            if (RunningGame.Wait(waited ? 50 : 0))
            {
                if (waited)
                {
                    _log.Write(LogLevel.Info, "Activity", "The earlier game of this process has ended.", null);
                }

                if (!_destroyed)
                {
                    return true;
                }

                RunningGame.Release();
                break;
            }

            if (!waited)
            {
                waited = true;
                _log.Write(LogLevel.Info, "Activity", "Waiting for the earlier game of this process to end.", null);
            }
        }

        return false;
    }

    private void End(int code)
    {
        if (_destroyed || IsFinishing)
        {
            return;
        }

        if (code == 0)
        {
            FinishAndRemoveTask();
            return;
        }

        new AlertDialog.Builder(this)
            .SetTitle(_errorTitle ?? "The game stopped")!
            .SetMessage(_errorText ?? $"It ended with code {code}. Details are in the log.")!
            .SetPositiveButton("OK", (_, _) => { })!
            .SetOnDismissListener(_listeners)!
            .Show();
    }

    private bool Debuggable => (ApplicationInfo!.Flags & ApplicationInfoFlags.Debuggable) != 0;

#if RS_DIAGNOSTICS
    private string[] LaunchArguments()
    {
        string? args = Debuggable ? Intent?.GetStringExtra("args") : null;
        return args is null || args.Length > MaxArgumentChars ? [] : args.Split(' ', StringSplitOptions.RemoveEmptyEntries);
    }
#endif

    /// <summary>Why the last process ended: this covers native crashes, hangs and the end for lack of memory.</summary>
    private void LogLastExit()
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(30) || GetSystemService(ActivityService) is not ActivityManager manager)
        {
            return;
        }

        foreach (ApplicationExitInfo exit in manager.GetHistoricalProcessExitReasons(PackageName, 0, 1))
        {
            _log.Write(LogLevel.Info, "Activity", $"The last process ended: {exit.Reason}, {exit.Description}", null);
        }
    }

    private void HideSystemBars()
    {
        if (OperatingSystem.IsAndroidVersionAtLeast(30))
        {
            if (!OperatingSystem.IsAndroidVersionAtLeast(35))
            {
                Window!.SetDecorFitsSystemWindows(false); // Later versions always draw edge to edge.
            }

            if (Window!.InsetsController is { } controller)
            {
                controller.SystemBarsBehavior = (int)WindowInsetsControllerBehavior.ShowTransientBarsBySwipe;
                controller.Hide(WindowInsets.Type.SystemBars());
            }
        }
        else
        {
#pragma warning disable CA1422 // The replacement starts with API 30.
            Window!.DecorView.SystemUiFlags = SystemUiFlags.ImmersiveSticky | SystemUiFlags.Fullscreen | SystemUiFlags.HideNavigation
                | SystemUiFlags.LayoutStable | SystemUiFlags.LayoutFullscreen | SystemUiFlags.LayoutHideNavigation;
#pragma warning restore CA1422
        }
    }

    private void ApplyInsets(WindowInsets insets)
    {
        if (OperatingSystem.IsAndroidVersionAtLeast(30))
        {
            var cutout = insets.GetInsets(WindowInsets.Type.DisplayCutout());
            _cutout = new SafeInsets(cutout.Left, cutout.Top, cutout.Right, cutout.Bottom);
            bool visible = insets.IsVisible(WindowInsets.Type.Ime());
            int keyboard = visible ? insets.GetInsets(WindowInsets.Type.Ime()).Bottom : 0;
            if (_keyboard > 0 && !visible && _view!.WantsText)
            {
                _view.WantsText = false;
                _session!.KeyboardClosed();
            }

            _keyboard = keyboard;
        }
        else if (insets.DisplayCutout is { } cutout)
        {
            _cutout = new SafeInsets(cutout.SafeInsetLeft, cutout.SafeInsetTop, cutout.SafeInsetRight, cutout.SafeInsetBottom);
        }

        UpdateMetrics();
    }

    private void UpdateMetrics()
    {
        if (_view is null || _session is null)
        {
            return;
        }

        float scale = _view.Scale;
        float density = Resources!.DisplayMetrics!.Density * scale;
        var safe = new SafeInsets(_cutout.Left * scale, _cutout.Top * scale, _cutout.Right * scale, _cutout.Bottom * scale);
        int refreshRate = (int)MathF.Round(_view.Display?.RefreshRate ?? 60);
        _surface!.RefreshRate = refreshRate;
        _session.Metrics(density, safe, _keyboard * scale, refreshRate);
    }

    private void ShowKeyboard(bool active)
    {
        if (_destroyed || _view is null || GetSystemService(InputMethodService) is not InputMethodManager input)
        {
            return;
        }

        _view.WantsText = active;
        input.RestartInput(_view);
        if (active)
        {
            _view.RequestFocus();
            input.ShowSoftInput(_view, ShowFlags.Implicit);
        }
        else
        {
            input.HideSoftInputFromWindow(_view.WindowToken, HideSoftInputFlags.None);
        }
    }

    private IAudioOutput? CreateAudio(Logger log)
    {
        var manager = (AudioManager?)GetSystemService(AudioService);
        _ = int.TryParse(manager?.GetProperty(AudioManager.PropertyOutputFramesPerBuffer), CultureInfo.InvariantCulture, out int burst);
        AudioTrackOutput? output = AudioTrackOutput.TryCreate(burst, log, Forget);
        if (output is not null)
        {
            lock (_audio)
            {
                _audio.Add(output);
            }

            RunOnUiThread(() =>
            {
                RequestAudioFocus();
                ApplyAudioState();
            });
        }

        return output;
    }

    private void Forget(AudioTrackOutput output)
    {
        lock (_audio)
        {
            _audio.Remove(output);
        }
    }

    private void ApplyAudioState()
    {
        lock (_audio)
        {
            foreach (AudioTrackOutput output in _audio)
            {
                output.SetPaused(!_resumed || _audioFocusLost);
            }
        }
    }

    private void RequestAudioFocus()
    {
        bool sound;
        lock (_audio)
        {
            sound = _audio.Count > 0;
        }

        if (!sound || !_resumed || _focusRequest is not null || GetSystemService(AudioService) is not AudioManager manager)
        {
            return;
        }

        _focusRequest = new AudioFocusRequestClass.Builder(AudioFocus.Gain)
            .SetAudioAttributes(new AudioAttributes.Builder().SetUsage(AudioUsageKind.Game)!.Build()!)
            .SetOnAudioFocusChangeListener(_listeners!)
            .Build();
        manager.RequestAudioFocus(_focusRequest!);
    }

    private void AbandonAudioFocus()
    {
        if (_focusRequest is not null && GetSystemService(AudioService) is AudioManager manager)
        {
            manager.AbandonAudioFocusRequest(_focusRequest);
            _focusRequest = null;
        }
    }

    /// <summary>One Java object for all callbacks of the system.</summary>
    private sealed class Listeners(GameActivity activity) : Java.Lang.Object,
        View.IOnApplyWindowInsetsListener,
        DisplayManager.IDisplayListener,
        PowerManager.IOnThermalStatusChangedListener,
        IOnBackInvokedCallback,
        AudioManager.IOnAudioFocusChangeListener,
        IDialogInterfaceOnDismissListener
    {
        public WindowInsets OnApplyWindowInsets(View v, WindowInsets insets)
        {
            activity.ApplyInsets(insets);
            return insets;
        }

        public void OnDisplayAdded(int displayId)
        {
        }

        public void OnDisplayChanged(int displayId) => activity.UpdateMetrics();

        public void OnDisplayRemoved(int displayId)
        {
        }

        public void OnThermalStatusChanged([GeneratedEnum] ThermalStatus status) =>
            activity._session?.Thermal((ThermalLevel)Math.Clamp((int)status, 0, (int)ThermalLevel.Critical));

        public void OnBackInvoked() => activity.Back();

        public void OnAudioFocusChange([GeneratedEnum] AudioFocus focusChange)
        {
            activity._audioFocusLost = focusChange is AudioFocus.Loss or AudioFocus.LossTransient;
            activity.ApplyAudioState();
        }

        public void OnDismiss(IDialogInterface? dialog) => activity.FinishAndRemoveTask();
    }
}
