using System;
using System.Globalization;
using System.IO;
using Android.App;
using Android.OS;
using RedStrata.Core.Diagnostics;
using RedStrata.Platform.Mobile;

namespace RedStrata.Platform.Android;

/// <summary>The <see cref="GamePlatform"/> of one activity.</summary>
internal static class AndroidPlatform
{
    private const int MaxCores = 64;

    public static GamePlatform Create(
        Activity activity, MobileSession session, ILogSink gameLog, ILogSink shellLog, Func<Logger, IAudioOutput?> createAudio, Action<string, string> showError)
    {
        long installed = activity.PackageManager!.GetPackageInfo(activity.PackageName!, 0)!.LastUpdateTime;
        var assets = new AndroidAssetFileSystem(activity.Assets!, DateTimeOffset.FromUnixTimeMilliseconds(installed).UtcDateTime);
        return new GamePlatform
        {
            Name = "android",
            CreateWindow = session.CreateWindow,
            CreateAudio = (_, audioLog) => createAudio(audioLog),
            CreateFonts = () => new AndroidFonts(assets, shellLog),
            Clipboard = new AndroidClipboard(activity.ApplicationContext!),
            Assets = assets,
            DataDirectory = activity.FilesDir!.AbsolutePath,
            Log = gameLog,
            ShowError = showError,
            WorkerThreads = SuggestWorkers(),
            DeviceInfo = $"{Build.Manufacturer} {Build.Model}, Android {Build.VERSION.Release}, {System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture}",
        };
    }

    private static int SuggestWorkers()
    {
        Span<int> frequencies = stackalloc int[MaxCores];
        int cores = Math.Min(System.Environment.ProcessorCount, MaxCores);
        for (int i = 0; i < cores; i++)
        {
            try
            {
                string text = File.ReadAllText($"/sys/devices/system/cpu/cpu{i}/cpufreq/cpuinfo_max_freq");
                _ = int.TryParse(text, NumberStyles.Integer | NumberStyles.AllowTrailingWhite, CultureInfo.InvariantCulture, out frequencies[i]);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                frequencies[i] = 0; // Unreadable cores are skipped.
            }
        }

        return MobileThreads.SuggestWorkers(frequencies[..cores]);
    }
}
