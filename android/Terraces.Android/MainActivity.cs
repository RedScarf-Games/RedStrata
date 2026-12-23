using System;
using Android.App;
using Android.Content.PM;
#if RS_MEASURE
using RedStrata.Measurement;
#endif
using RedStrata.Platform;
using RedStrata.Platform.Android;

namespace Terraces.Android;

/// <summary>Runs <see cref="TerracesApp"/>, unchanged.</summary>
[Activity(Name = "dev.redstrata.terraces.MainActivity", MainLauncher = true,
    Theme = "@android:style/Theme.DeviceDefault.NoActionBar.Fullscreen", LaunchMode = LaunchMode.SingleTask,
    ScreenOrientation = ScreenOrientation.SensorLandscape, ConfigurationChanges = HandledChanges)]
public sealed class MainActivity : GameActivity
{
    protected override int RunGame(GamePlatform platform, string[] args)
    {
#if RS_MEASURE
        if (args.Length > 0)
        {
            CheckStart.ClearLog(platform); // Arguments are given by checks only.
        }

#endif
        return ConsoleFile.Run(platform, () =>
        {
#if RS_MEASURE
            bool slopes = Array.IndexOf(args, SelfCheckRun.SlopesArgument) >= 0;
            if (slopes || Array.IndexOf(args, SelfCheckRun.Argument) >= 0)
            {
                var run = new SelfCheckRun(platform, LoseContext, slopes);
                Drive(run.Frame);
                return run.Run();
            }

            if (Array.IndexOf(args, LoadCheckApp.Argument) >= 0)
            {
                return LoadCheckApp.Run(platform);
            }
#endif
            var game = new TerracesApp();
#if RS_MEASURE
            Measure(() => FrameStateOfTerraces.Read(game));
#endif
            return game.Run(platform, args);
        });
    }
}
