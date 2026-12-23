using System;
#if RS_MEASURE
using System.IO;
#endif
using Android.App;
using Android.Content.PM;
#if RS_MEASURE
using RedStrata.Measurement;
#endif
using RedStrata.Platform;
using RedStrata.Platform.Android;

namespace Delve.Android;

[Activity(
    Name = "dev.redstrata.delve.MainActivity",
    MainLauncher = true,
    Theme = "@android:style/Theme.DeviceDefault.NoActionBar.Fullscreen",
    LaunchMode = LaunchMode.SingleTask,
    ScreenOrientation = ScreenOrientation.SensorLandscape,
    ConfigurationChanges = HandledChanges)]
public sealed class MainActivity : GameActivity
{
    // As Program.cs of the sample does it on Windows.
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
#if RS_MEASURE
            if (args is [NightRun.Argument, var directory, var seed] && ulong.TryParse(seed, out ulong parsed))
            {
                return NightRun.Run(Path.Combine(platform.DataDirectory, directory), parsed, Console.WriteLine);
            }

#endif
#if RS_MEASURE
            bool spawnMobs = args is [FrameStateOfDelve.MobsArgument];
            bool soak = args is [SoakRun.Argument];
            if (spawnMobs || soak)
            {
                args = [];
            }

#endif
            if (!DelveOptions.TryParse(args, out DelveOptions options, out string? error))
            {
                Console.WriteLine("delve: " + error);
                Console.WriteLine(DelveOptions.Usage);
                return 2;
            }

            var app = new DelveApp(options, platform);
#if RS_MEASURE
            Measure(new FrameStateOfDelve(app, spawnMobs, soak).Read);
#endif
            return app.Run();
        });
    }
}
