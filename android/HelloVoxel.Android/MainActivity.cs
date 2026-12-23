using System;
using Android.App;
using Android.Content.PM;
#if RS_MEASURE
using RedStrata.Measurement;
#endif
using RedStrata.Platform;
using RedStrata.Platform.Android;

namespace HelloVoxel.Android;

[Activity(
    Name = "dev.redstrata.hellovoxel.MainActivity",
    MainLauncher = true,
    Theme = "@android:style/Theme.DeviceDefault.NoActionBar.Fullscreen",
    LaunchMode = LaunchMode.SingleTask,
    ScreenOrientation = ScreenOrientation.SensorLandscape,
    ConfigurationChanges = HandledChanges)]
public sealed class MainActivity : GameActivity
{
    // The sample prints its result: it goes to a file too.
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
            if (Array.IndexOf(args, SelfCheck.Argument) >= 0)
            {
                CheckStart.LogSubpixelBits(platform, Console.WriteLine);
                return SelfCheckRun.Run(platform.DataDirectory, Console.WriteLine);
            }
#endif
            var game = new HelloGame();
#if RS_MEASURE
            Measure(() => FrameStateOfHello.Read(game));
#endif
            return game.Run(platform, args);
        });
    }
}
