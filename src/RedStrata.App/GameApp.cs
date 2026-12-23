using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using RedStrata.Core.Diagnostics;
using RedStrata.Core.IO;
using RedStrata.Platform;
using RedStrata.Render.GL;

namespace RedStrata.App;

/// <summary>
/// Base class of a game with a window. A frame is: window events, input, <see cref="OnFrame"/>, <see cref="OnStep"/> for every full step,
/// <see cref="OnDraw"/>. While <see cref="OnLoading"/> says that the game is not ready, a frame is only that and <see cref="OnDrawLoading"/>. Everything runs on the thread that calls <see cref="Run(GamePlatform, string[])"/>.
/// An exception from a callback ends the run with code 1; owned objects are still disposed. Only <see cref="OnSuspend"/> differs.
/// </summary>
public abstract class GameApp : IFrameCallbacks, IWindowLifecycle
{
    /// <summary>Log lines in a crash report.</summary>
    private const int ReportLines = 100;

    private readonly GameSettings _settings;
    private readonly RelayLogSink _log;
    private readonly List<IDisposable> _owned = new();
    private readonly List<string> _screenshots = new();
    private bool _used;
    private GamePlatform? _platform;
    private LaunchOptions? _launch;
    private IGameWindow? _window;
    private AppGraphics? _graphics;
    private FrameLoop? _loop;
    private DeviceCare? _care;
    private bool _loaded;

    /// <summary><see cref="OnLoading"/> has returned true. Until then the game gets none of the other callbacks.</summary>
    private bool _ready;
    private bool _resetWhileLoading;

    /// <summary>The game does not know of the suspension, so it does not hear of its end either.</summary>
    private bool _suspendedWhileLoading;
    private bool _crashed;
    private bool _failed;
    private bool _finalPictureDue;
    private string _rendererName = "";

    /// <summary>First <see cref="Fail"/> before the game was ready.</summary>
    private string? _startError;

    /// <summary>What the player is told after the end, or null.</summary>
    private string? _errorText;

    /// <summary>First error of a lifecycle callback. The window must not see it, so it ends the run after the pump.</summary>
    private ExceptionDispatchInfo? _lifecycleError;

    protected GameApp(GameSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _settings = settings;
        _log = new RelayLogSink(settings.LogSink ?? new ConsoleLogSink());
        Log = new Logger(_log, settings.Title);
    }

    /// <summary>Tests without OpenGL replace it.</summary>
    internal Func<IGameWindow, AppGraphics?> CreateGraphics { get; set; } = AppGraphics.Create;

    /// <summary>
    /// Creates the window, runs the game to its end and releases everything. Returns 0 for success, 1 for a failure and 2 for bad
    /// arguments. An instance runs once.
    /// </summary>
    public int Run(GamePlatform platform, string[] args)
    {
        ArgumentNullException.ThrowIfNull(platform);
        ArgumentNullException.ThrowIfNull(args);
        RequireUnused();
        if (LaunchOptions.TryParse(args, _settings, out LaunchOptions launch, out string error))
        {
            return Run(platform, launch);
        }

        Use(platform);
        LogError($"{error} {LaunchOptions.Usage(_settings)}", null);
        DisposeOwned();
        return 2;
    }

    /// <inheritdoc cref="Run(GamePlatform, string[])"/>
    public int Run(GamePlatform platform, LaunchOptions launch)
    {
        ArgumentNullException.ThrowIfNull(platform);
        ArgumentNullException.ThrowIfNull(launch);
        if (Start(platform, launch))
        {
            while (RunFrame())
            {
            }
        }

        return Finish();
    }

    /// <summary>
    /// Like <see cref="Run(GamePlatform, string[])"/> on a platform that has only this window: no sound, fonts or clipboard, assets beside the
    /// program and data relative to the working directory.
    /// </summary>
    public int Run(Func<GameWindowOptions, IGameWindow> createWindow, string[] args) => Run(WindowOnly(createWindow), args);

    /// <inheritdoc cref="Run(Func{GameWindowOptions, IGameWindow}, string[])"/>
    public int Run(Func<GameWindowOptions, IGameWindow> createWindow, LaunchOptions launch) => Run(WindowOnly(createWindow), launch);

    /// <summary>The window and OpenGL are ready. The clock starts when this returns.</summary>
    protected virtual void OnLoad()
    {
    }

    /// <summary>
    /// For a game that has to wait, for example for a server: return false until it can begin. It is called right after <see cref="OnLoad"/>,
    /// before the first picture, and then once per frame. If the first call returns true, as it does by default, there is no loading at all.
    /// <para>
    /// Until then the game gets no other callback than this and <see cref="OnDrawLoading"/>, so nothing else has to expect a half loaded game.
    /// That holds for <see cref="OnSuspend"/> and <see cref="OnExit"/> too: there is nothing to save. The mouse is free. Escape, the back button
    /// of a phone and closing the window end the game. If it cannot begin, call <see cref="Fail"/> and <see cref="Quit"/>; the player then sees
    /// the message.
    /// </para>
    /// </summary>
    /// <param name="dt">Real time since the previous call, at most 0.25 s; 0 in the first one.</param>
    protected virtual bool OnLoading(double dt) => true;

    /// <summary>
    /// Draws a frame while the game loads. By default <see cref="LoadingText"/> in the middle of a dark window. Not called while the window is
    /// minimised. Use engine classes only, because <see cref="OnGraphicsReset"/> waits until the game is ready.
    /// </summary>
    protected virtual void OnDrawLoading()
    {
        if (_graphics is not { Hud: { } hud } || _window is not { } window)
        {
            return;
        }

        float size = Math.Max(16, window.Height / 30);
        hud.Begin(window.Width, window.Height);
        hud.DrawRect(0, 0, window.Width, window.Height, 0.07f, 0.08f, 0.10f, 1);
        hud.DrawText(LoadingText, (window.Width - hud.MeasureText(LoadingText, size, false)) / 2, (window.Height - size) / 2, size, 0xFFE6E6E6, false);
        hud.End();
    }

    /// <summary>
    /// Every frame, also while minimised. For looking, clicks and what is only shown. <paramref name="dt"/> is real time, at most 0.25 s.
    /// </summary>
    protected virtual void OnFrame(double dt)
    {
    }

    /// <summary>Zero or more times per frame with a fixed <paramref name="dt"/>. For movement and simulation.</summary>
    protected virtual void OnStep(double dt)
    {
    }

    /// <summary>Draws the frame. Not called while the window is minimised.</summary>
    protected virtual void OnDraw()
    {
    }

    /// <summary>
    /// After a normal end, before anything is disposed. Also called when <see cref="OnLoad"/> called <see cref="Quit"/>. Not called after an
    /// exception or when the game ends before <see cref="OnLoading"/> returned true, and not when the system ends a suspended game: save in <see cref="OnSuspend"/> too.
    /// </summary>
    protected virtual void OnExit()
    {
    }

    /// <summary>
    /// Save here: the process may be killed afterwards. On Android the game leaves the screen, on Windows the user logs off, or the computer
    /// shuts down or goes to sleep. Do not use OpenGL. Comes between two frames. An exception is logged and the game goes on, so that the
    /// next <see cref="OnSuspend"/> or <see cref="OnExit"/> can save.
    /// </summary>
    protected virtual void OnSuspend()
    {
    }

    /// <summary>The game goes on after <see cref="OnSuspend"/>.</summary>
    protected virtual void OnResume()
    {
    }

    /// <summary>The system is short of memory: drop what can be made again. Critical: save too.</summary>
    protected virtual void OnMemoryLow(bool critical)
    {
    }

    /// <summary>
    /// The OpenGL context was replaced. Only for OpenGL objects made outside the engine classes; those of the engine are ready again.
    /// </summary>
    protected virtual void OnGraphicsReset()
    {
    }

    /// <summary>Available from the start of the run on.</summary>
    protected GamePlatform Platform => _platform ?? throw NotRunning(nameof(Platform));

    /// <summary>
    /// How the game was started, with the values of <see cref="GameSettings.Options"/>. Available from <see cref="OnLoad"/> on, like the window and
    /// the renderers.
    /// </summary>
    protected LaunchOptions Launch => _launch ?? throw NotRunning(nameof(Launch));

    /// <summary>
    /// A timed run without a player: <see cref="LaunchOptions.Seconds"/> is above 0. Its window is hidden unless <see cref="LaunchOptions.Show"/>
    /// is set.
    /// </summary>
    protected bool Unattended => Launch.Seconds > 0;

    /// <summary>The raw window, for UI code. Do not pump, swap or dispose it.</summary>
    protected IGameWindow Window => _window ?? throw NotRunning(nameof(Window));

    /// <summary>Usable from the constructor on.</summary>
    protected InputMap Input { get; } = new();

    protected GlApi Gl => Graphics(nameof(Gl)).Gl;

    protected VoxelRenderer Renderer => Graphics(nameof(Renderer)).Renderer;

    /// <summary>
    /// Starts with the system font, or the built-in one where the platform has none. <see cref="HudRenderer.SetFont"/> chooses another; null
    /// is the built-in one.
    /// </summary>
    protected HudRenderer Hud => Graphics(nameof(Hud)).Hud;

    /// <summary>
    /// Null at first. A game that can see less far gives one here and applies <see cref="ViewGovernor.Radius"/> to its view every frame. On a
    /// touch device it gets the time of every drawn frame and the heat, and steps down before <see cref="OnMemoryLow"/>; elsewhere its radius
    /// stays at the maximum. Null switches it off, for example while a world loads, when slow frames say nothing about the game. The frame
    /// limit of a hot device does not need it, see <see cref="GameSettings.SpareDevice"/>.
    /// </summary>
    protected ViewGovernor? Governor { get; set; }

    protected Logger Log { get; }

    /// <summary>
    /// Where the time of this frame lies between the last two steps, 0 to 1. For drawing smoothly with few steps per second. Up to date in
    /// <see cref="OnDraw"/>; before that it is the value of the previous frame. 1 when the game has no steps.
    /// </summary>
    protected double StepAlpha => _loop?.StepAlpha ?? 0;

    /// <summary>Number of frames drawn.</summary>
    protected long FrameCount => _loop?.FrameCount ?? 0;

    /// <summary>What <see cref="OnDrawLoading"/> shows. It may change while the game loads.</summary>
    protected string LoadingText { get; set => field = value ?? throw new ArgumentNullException(nameof(value)); } = "Loading...";

    /// <summary>Real seconds from the end of <see cref="OnLoad"/> to the begin of this frame, with those of <see cref="OnLoading"/>. In <see cref="OnExit"/>: length of the run.</summary>
    protected double Elapsed => _loop?.Elapsed ?? 0;

    /// <summary>
    /// The item is disposed at exit, in reverse order, also after an exception. Returns the item.
    /// </summary>
    protected T Own<T>(T item) where T : IDisposable
    {
        ArgumentNullException.ThrowIfNull(item);
        _owned.Add(item);
        return item;
    }

    /// <summary>Disposes an owned item now.</summary>
    protected void Release(IDisposable item)
    {
        ArgumentNullException.ThrowIfNull(item);
        int index = _owned.LastIndexOf(item);
        if (index < 0)
        {
            throw new ArgumentException("The item is not owned.", nameof(item));
        }

        _owned.RemoveAt(index);
        item.Dispose();
    }

    /// <summary>Ends the run after this frame. In <see cref="OnLoad"/>: no frame runs.</summary>
    protected void Quit() => (_loop ?? throw NotRunning(nameof(Quit))).Quit();

    /// <summary>
    /// Logs an error and makes the run return 1. The loop goes on. If the game ends before its first frame or while it loads, the player sees
    /// the first message.
    /// </summary>
    protected void Fail(string message)
    {
        _failed = true;
        LogError(message, null);
        _startError ??= _ready ? null : message;
    }

    /// <summary>
    /// Writes the next drawn frame to a .png or .bmp file. A relative path goes through <see cref="GamePlatform.DataPath"/>. If that is impossible, it counts as <see cref="Fail"/>. Another extension throws.
    /// </summary>
    protected void RequestScreenshot(string path)
    {
        _screenshots.Add(Screenshot.CheckPath(path, nameof(path)));
    }

    void IFrameCallbacks.Frame(double dt)
    {
        if (_lifecycleError is { } error)
        {
            _lifecycleError = null;
            error.Throw();
        }

        _care?.Begin(dt);
        if (_ready || FinishLoading(dt))
        {
            OnFrame(dt);
        }
    }

    void IFrameCallbacks.Step(double dt)
    {
        if (_ready)
        {
            OnStep(dt);
        }
    }

    void IFrameCallbacks.Draw()
    {
        if (_ready)
        {
            OnDraw();
        }
        else
        {
            OnDrawLoading();
        }
    }

    void IFrameCallbacks.Drawn(bool last)
    {
        _care?.End(_ready ? Governor : null); // Before a screenshot, which is slow. Slow frames while loading say nothing about the game.
        if (last && _finalPictureDue)
        {
            _finalPictureDue = false;
            _screenshots.Add(Launch.ScreenshotPath!);
        }

        if (_screenshots.Count > 0)
        {
            WriteScreenshots();
        }

        _graphics?.Gl.InvalidateDepth(); // The last use of this frame. Only the swap follows.
    }

    void IWindowLifecycle.Suspending()
    {
        Input.ReleaseAll();
        _suspendedWhileLoading = !_ready;
        if (!_ready)
        {
            return;
        }

        try
        {
            OnSuspend();
        }
        catch (Exception e)
        {
            LogError("The game could not save before it was suspended.", e);
        }
    }

    void IWindowLifecycle.Resumed()
    {
        if (_ready && !_suspendedWhileLoading)
        {
            Guard(static app => app.OnResume());
        }

        _suspendedWhileLoading = false;
    }

    void IWindowLifecycle.MemoryLow(bool critical)
    {
        if (!_ready)
        {
            return;
        }

        if (_care is not null)
        {
            Governor?.StepDown();
        }

        if (critical)
        {
            Guard(static app => app.OnMemoryLow(true));
        }
        else
        {
            Guard(static app => app.OnMemoryLow(false));
        }
    }

    void IWindowLifecycle.GraphicsReset() => Guard(static app =>
    {
        app._graphics?.Gl.RestoreResources();
        if (app._ready)
        {
            app.OnGraphicsReset();
        }
        else
        {
            app._resetWhileLoading = true;
        }
    });

    /// <summary>First part of a run. Platforms that call the game once per frame use the parts directly. Returns false if no frame may run.</summary>
    internal bool Start(GamePlatform platform, LaunchOptions launch)
    {
        RequireUnused();
        Use(platform);
        launch = launch with
        {
            SaveDirectory = platform.DataPath(launch.SaveDirectory),
            ScreenshotPath = launch.ScreenshotPath is { } picture ? platform.DataPath(picture) : null,
        };
        _launch = launch;
        AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;
        _finalPictureDue = launch.ScreenshotPath is not null;
        try
        {
            _window = platform.CreateWindow(new GameWindowOptions
            {
                Title = _settings.Title,
                Width = _settings.Width,
                Height = _settings.Height,
                VSync = _settings.VSync,
                Hidden = launch.Seconds > 0 && !launch.Show,
            }) ?? throw new InvalidOperationException("No window was created.");
            _graphics = CreateGraphics(_window);
            _rendererName = _graphics?.Gl.RendererName ?? "";
            _graphics?.UseSystemFont(platform.CreateFonts, Log);
            _care = _settings.SpareDevice ? new DeviceCare(_window) : null;
            _loop = new FrameLoop(_window, Input, this, _settings.StepsPerSecond, _settings.EscapeQuits, launch.Seconds);
            OnLoad();
            _ready = _loop.Ending || IsReady(0); // After Quit in OnLoad nothing is loaded any more, but OnExit comes.
            Input.Loading = !_ready;
            _loop.Start();
            _loaded = true;
            if (_window is ISuspendableWindow suspendable)
            {
                suspendable.Lifecycle = this; // Not earlier: before the end of OnLoad there is nothing to save.
            }

            return !_loop.Ending;
        }
        catch (Exception e)
        {
            Crash("The game could not start.", e);
            return false;
        }
    }

    /// <summary>One frame. Returns false when it was the last one.</summary>
    internal bool RunFrame()
    {
        try
        {
            return _loop!.RunFrame();
        }
        catch (GraphicsLostException e)
        {
            ((IWindowLifecycle)this).Suspending(); // The game itself is fine, so it can save.
            Crash("The graphics card was reset.", e);
            return false;
        }
        catch (Exception e)
        {
            Crash(_ready ? "The game stopped because of an error." : "The game could not start.", e);
            return false;
        }
    }

    /// <summary>
    /// Asks the game. One that has failed and ends does not become ready, whatever it returns, so the player gets the message.
    /// </summary>
    private bool IsReady(double dt) => OnLoading(dt) && !(_startError is not null && _loop!.Ending);

    /// <summary>Asks the game whether it is ready, and gives it its input and its clock when it is.</summary>
    private bool FinishLoading(double dt)
    {
        if (!IsReady(dt))
        {
            return false;
        }

        _ready = true;
        Input.Loading = false;
        _loop!.SkipTime(); // Setting up the world may have taken long.
        if (_resetWhileLoading)
        {
            OnGraphicsReset();
        }

        return true;
    }

    /// <summary>Last part of a run, also after a failure. Returns the exit code.</summary>
    internal int Finish()
    {
        try
        {
            if (_window is ISuspendableWindow suspendable)
            {
                suspendable.Lifecycle = null; // OnExit saves, and afterwards there is no game left to call.
            }

            _loop?.Stop();
            Input.Detach(); // Saving can take a while; the player needs the cursor meanwhile.
            if (_loaded && !_crashed)
            {
                if (_ready)
                {
                    _errorText = FrameCount == 0 ? _startError : null;
                    OnExit();
                }
                else
                {
                    if (Launch.Seconds > 0)
                    {
                        Fail("The game was still loading when the run ended.");
                    }

                    _errorText = _startError;
                }

                ReportMissingScreenshots();
            }
        }
        catch (Exception e)
        {
            Crash("The game did not end cleanly.", e);
        }

        DisposeOwned();
        TryDispose(_graphics);
        TryDispose(_window);
        _graphics = null;
        _window = null;
        AppDomain.CurrentDomain.UnhandledException -= OnUnhandledException;
        ShowError(); // After the disposal: everything is saved, and no window is in front of the message.
        return _failed ? 1 : 0;
    }

    private static GamePlatform WindowOnly(Func<GameWindowOptions, IGameWindow> createWindow)
    {
        ArgumentNullException.ThrowIfNull(createWindow);
        return new GamePlatform { Name = "custom", CreateWindow = createWindow, Assets = new ReadOnlyFolder(AppContext.BaseDirectory) };
    }

    private void Use(GamePlatform platform)
    {
        _used = true;
        _platform = platform;
        if (_settings.LogSink is not null)
        {
            return;
        }

        ILogSink log = platform.Log ?? new ConsoleLogSink();
        _log.Target = ReportDirectory is { } directory
            ? new FanOutLogSink(new FileLogSink(Path.Combine(directory, "game.log"), LogLevel.Info), log) // The file never throws.
            : log;
    }

    private string? ReportDirectory => _settings.LogDirectory.Length == 0 ? null : Platform.DataPath(_settings.LogDirectory);

    /// <summary>
    /// An exception on another thread, for example of a job, ends the process as soon as this returns. The game is still running, so there is
    /// only the report.
    /// </summary>
    private void OnUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception error)
        {
            Crash("The game stopped because of an error on another thread.", error);
            ShowError();
        }
    }

    private void ShowError()
    {
        if (_errorText is not { } text || _launch is not { Seconds: 0 } || Platform.ShowError is not { } show)
        {
            return;
        }

        _errorText = null;
        try
        {
            show(_settings.Title, text);
        }
        catch (Exception e)
        {
            LogError("The error message could not be shown.", e);
        }
    }

    private string? WriteReport(Exception error)
    {
        if (ReportDirectory is not { } directory)
        {
            return null;
        }

        Assembly game = GetType().Assembly;
        string version = game.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "";
        string device = $"{Platform.Name}, {Platform.DeviceInfo}, {RuntimeInformation.OSDescription}, {_rendererName}";
        return CrashReport.Write(directory, _settings.Title, version, device, error, _log.Tail(ReportLines));
    }

    private void Guard(Action<GameApp> callback)
    {
        try
        {
            callback(this);
        }
        catch (Exception e)
        {
            _lifecycleError ??= ExceptionDispatchInfo.Capture(e);
        }
    }

    private void RequireUnused()
    {
        if (_used)
        {
            throw new InvalidOperationException("A GameApp runs only once. Create a new instance.");
        }
    }

    private static InvalidOperationException NotRunning(string member) => new($"{member} is available from OnLoad to OnExit.");

    private AppGraphics Graphics(string member) => _graphics ?? throw NotRunning(member);

    private void WriteScreenshots()
    {
        byte[]? pixels = null;
        foreach (string path in _screenshots)
        {
            try
            {
                pixels ??= Screenshot.ReadRgba(Window);
                Screenshot.Write(Platform.DataPath(path), Window.Width, Window.Height, pixels);
            }
            catch (Exception e)
            {
                _failed = true;
                LogError($"Screenshot {path} could not be written.", e);
            }
        }

        _screenshots.Clear();
    }

    private void ReportMissingScreenshots()
    {
        if (_finalPictureDue)
        {
            _screenshots.Add(Launch.ScreenshotPath!);
        }

        foreach (string path in _screenshots)
        {
            Fail($"Screenshot {path} was not written: no frame was drawn for it, because the window is minimised or the game does not run any more.");
        }
    }

    private void Crash(string message, Exception error)
    {
        bool first = !_crashed;
        _crashed = true;
        _failed = true;
        LogError(message, error);
        if (first)
        {
            string? report = WriteReport(error);
            _errorText = $"{message}\n\n{error.Message}" + (report is null ? "" : $"\n\nDetails are in {report}");
        }
    }

    /// <summary>A broken sink must not keep the world from being saved by the disposal that follows.</summary>
    private void LogError(string message, Exception? error)
    {
        try
        {
            Log.Error(message, error);
        }
        catch (Exception)
        {
            _failed = true;
        }
    }

    private void DisposeOwned()
    {
        while (_owned.Count > 0)
        {
            IDisposable item = _owned[^1];
            _owned.RemoveAt(_owned.Count - 1);
            TryDispose(item);
        }
    }

    private void TryDispose(IDisposable? item)
    {
        try
        {
            item?.Dispose();
        }
        catch (Exception e)
        {
            _failed = true;
            LogError($"{item!.GetType().Name} could not be released.", e);
        }
    }

    /// <summary>The platform and its log are known only when the run starts, but the game may keep <see cref="Log"/> from its constructor on.</summary>
    private sealed class RelayLogSink(ILogSink target) : ILogSink
    {
        private readonly RingLogSink _last = new(ReportLines);
        private volatile ILogSink _target = target;

        public ILogSink Target
        {
            set => _target = value;
        }

        public string[] Tail(int count) => _last.Tail(count);

        public void Write(LogLevel level, string category, string message, Exception? error)
        {
            _last.Write(level, category, message, error);
            _target.Write(level, category, message, error);
        }
    }
}
