using System;
using RedStrata.Platform;
using RedStrata.Platform.Mobile;
using RedStrata.Platform.Win32;

namespace Delve;

/// <summary>Strata Delve on Windows.</summary>
public static class Program
{
    /// <summary>Returns 0 for success, 1 for a failure and 2 for bad arguments.</summary>
    public static int Main(string[] args)
    {
        if (!DelveOptions.TryParse(args, out DelveOptions options, out string? error))
        {
            Console.Error.WriteLine("delve: " + error);
            Console.Error.WriteLine(DelveOptions.Usage);
            return 2;
        }

        GamePlatform platform = Win32Platform.Create(); // Paths of the command line are relative to the working directory.
        if (options.TouchDensity is > 0 and float density)
        {
            // A camera hole on the left and the gesture bar below, as on a common phone.
            var safe = new SafeInsets(32 * density, 0, 0, 16 * density);
            platform = platform with { CreateWindow = TouchSimulation.Wrap(platform.CreateWindow, density, safe) };
        }

        return new DelveApp(options, platform).Run();
    }
}
