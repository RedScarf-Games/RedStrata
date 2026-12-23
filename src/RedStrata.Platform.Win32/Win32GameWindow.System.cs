using System;
using RedStrata.Platform.Win32.Native;

namespace RedStrata.Platform.Win32;

/// <summary>Log-off, shutdown and sleep.</summary>
public sealed partial class Win32GameWindow : ISuspendableWindow
{
    private const int MaxFrameRateLimit = 1000;

    /// <summary>The computer goes to sleep or the session ends.</summary>
    private bool _systemSuspends;

    /// <summary>What <see cref="Lifecycle"/> was told last.</summary>
    private bool _reportedSuspended;

    /// <inheritdoc/>
    public IWindowLifecycle? Lifecycle { get; set; }

    /// <summary>Always <see cref="ThermalLevel.None"/>: Windows does not tell.</summary>
    public ThermalLevel Thermal => ThermalLevel.None;

    /// <inheritdoc/>
    public int MaxFrameRate
    {
        get;
        set => field = value is >= 0 and <= MaxFrameRateLimit
            ? value
            : throw new ArgumentOutOfRangeException(nameof(MaxFrameRate), value, $"MaxFrameRate must be 0 to {MaxFrameRateLimit}.");
    }

    /// <summary>
    /// Handles WM_ENDSESSION. Windows may end the process as soon as the message is answered, so the game saves inside it. WM_QUERYENDSESSION
    /// needs no answer of its own: the default is yes, and another program may still cancel the shutdown.
    /// </summary>
    private void OnEndSession(bool ending)
    {
        if (ending)
        {
            _systemSuspends = true;
            _closeRequested = true;
            ReportSystemState();
        }
    }

    /// <summary>Handles WM_POWERBROADCAST. Windows waits about two seconds before it sleeps.</summary>
    private void OnPower(nuint what)
    {
        if (what == Win32Const.PbtApmSuspend)
        {
            _systemSuspends = true;
        }
        else if (what is Win32Const.PbtApmResumeAutomatic or Win32Const.PbtApmResumeSuspend)
        {
            _systemSuspends = false;
        }

        ReportSystemState();
    }

    /// <summary>
    /// Tells the game, but only between two frames. Windows can deliver these messages during other calls too; the next pump reports them then.
    /// </summary>
    private void ReportSystemState()
    {
        if (!_pumping || _redrawing || _systemSuspends == _reportedSuspended || Lifecycle is not { } lifecycle)
        {
            return;
        }

        _reportedSuspended = _systemSuspends;
        if (_systemSuspends)
        {
            lifecycle.Suspending();
        }
        else
        {
            lifecycle.Resumed();
        }
    }
}
