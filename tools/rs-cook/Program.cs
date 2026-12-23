using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using RedStrata.Assets;
using RedStrata.Assets.Pipeline.Cooking;
using RedStrata.Assets.Pipeline.Dev;
using RedStrata.Core.IO;
using RedStrata.Core.Jobs;
using RedStrata.Core.Serialization;

namespace RedStrata.Cook;

/// <summary>Entry point: command dispatch and exit-code policy.</summary>
public static class Program
{
    private const int ExitOk = 0;
    private const int ExitAssetErrors = 1;
    private const int ExitUsageOrIo = 2;

    private static readonly string[] CookValueOptions = { "--out", "--platform", "--cache", "--jobs", "--compression" };
    private static readonly string[] CookFlagOptions = { "--verbose", "--help" };
    private static readonly string[] HelpOnly = Array.Empty<string>();

    public static int Main(string[] args)
    {
        try
        {
            return Run(args);
        }
        catch (UsageException ex)
        {
            Console.Error.WriteLine($"rs-cook: {ex.Message}");
            Console.Error.WriteLine("Run 'rs-cook --help' for usage.");
            return ExitUsageOrIo;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or WireFormatException
                                   or DirectoryNotFoundException or ArgumentException or InvalidDataException)
        {
            Console.Error.WriteLine($"rs-cook: error: {ex.Message}");
            return ExitUsageOrIo;
        }
    }

    private static int Run(string[] args)
    {
        if (args.Length == 0 || args[0] is "--help" or "-h" or "help")
        {
            Usage.WriteMain(Console.Out);
            return ExitOk;
        }

        string command = args[0];
        string[] rest = args[1..];
        bool wantsHelp = Array.IndexOf(rest, "--help") >= 0 || Array.IndexOf(rest, "-h") >= 0;

        switch (command)
        {
            case "cook":
                if (wantsHelp) { Usage.WriteCook(Console.Out); return ExitOk; }
                return CmdCook(rest);
            case "list":
                if (wantsHelp) { Usage.WriteList(Console.Out); return ExitOk; }
                return CmdList(rest);
            case "verify":
                if (wantsHelp) { Usage.WriteVerify(Console.Out); return ExitOk; }
                return CmdVerify(rest);
            case "watch":
                if (wantsHelp) { Usage.WriteWatch(Console.Out); return ExitOk; }
                return CmdWatch(rest);
            case "selftest":
                if (wantsHelp) { Console.Out.WriteLine("Usage: rs-cook selftest <dir>"); return ExitOk; }
                return CmdSelfTest(rest);
            default:
                throw new UsageException($"unknown command '{command}'");
        }
    }

    private static int CmdCook(string[] rest)
    {
        CliArgs a = CliArgs.Parse(rest, CookValueOptions, CookFlagOptions);
        string source = RequireSingleSource(a, "cook");
        string out_ = RequireOut(a);
        CookSettings settings = ReadSettings(a);

        using var jobs = new JobScheduler(settings.Jobs, "rs-cook");
        var cooker = new AssetCooker(ProcessorRegistry.CreateDefault(), settings.Platform, jobs, settings.CacheDir);
        CookReport report = cooker.CookToPak(source, out_, writeOnErrors: true);

        PrintSummary(report, out_, settings.Verbose);
        return report.Failed > 0 ? ExitAssetErrors : ExitOk;
    }

    private static int CmdList(string[] rest)
    {
        CliArgs a = CliArgs.Parse(rest, HelpOnly, Array.Empty<string>());
        string pak = RequireSingle(a, "list", "pakPath");
        using RsPakFile file = RsPakFile.Open(new PhysicalFileSystem(), pak);

        var infos = new List<PakEntryInfo>(file.Count);
        for (int i = 0; i < file.Count; i++)
        {
            infos.Add(file.GetInfo(i));
        }
        infos.Sort((x, y) => string.CompareOrdinal(x.Path, y.Path));

        Console.Out.WriteLine($"{"id",-18} {"type",-5} {"size",10} {"stored",10}  path");
        long totalRaw = 0;
        long totalStored = 0;
        foreach (PakEntryInfo e in infos)
        {
            totalRaw += e.RawSize;
            totalStored += e.StoredSize;
            Console.Out.WriteLine($"0x{e.Id.Value:X16} {FourCcText(e.FourCC),-5} {e.RawSize,10} {e.StoredSize,10}  {e.Path}");
        }
        Console.Out.WriteLine($"{infos.Count} entries, {totalRaw} bytes raw, {totalStored} bytes stored.");
        return ExitOk;
    }

    private static int CmdVerify(string[] rest)
    {
        CliArgs a = CliArgs.Parse(rest, HelpOnly, Array.Empty<string>());
        string pak = RequireSingle(a, "verify", "pakPath");
        using RsPakFile file = RsPakFile.Open(new PhysicalFileSystem(), pak);

        int bad = 0;
        for (int i = 0; i < file.Count; i++)
        {
            PakEntryInfo e = file.GetInfo(i);
            try
            {
                _ = file.ReadDecompressed(i);
            }
            catch (Exception ex) when (ex is WireFormatException or InvalidDataException or IOException)
            {
                bad++;
                Console.Error.WriteLine($"error: {e.Path}: {ex.Message}");
            }
        }

        if (bad > 0)
        {
            Console.Out.WriteLine($"verify failed: {bad} of {file.Count} entries bad");
            return ExitAssetErrors;
        }
        Console.Out.WriteLine($"verify ok: {file.Count} entries");
        return ExitOk;
    }

    private static int CmdWatch(string[] rest)
    {
        CliArgs a = CliArgs.Parse(rest, CookValueOptions, CookFlagOptions);
        string source = RequireSingleSource(a, "watch");
        string out_ = RequireOut(a);
        CookSettings settings = ReadSettings(a);

        using var jobs = new JobScheduler(settings.Jobs, "rs-cook-watch");
        var cooker = new AssetCooker(ProcessorRegistry.CreateDefault(), settings.Platform, jobs, settings.CacheDir);
        var gate = new object();
        var stop = new ManualResetEventSlim(false);

        void CookAndWrite(string reason)
        {
            lock (gate)
            {
                CookReport report = cooker.CookToPak(source, out_, writeOnErrors: true);
                Console.Out.WriteLine($"[{DateTime.Now:HH:mm:ss}] {reason}");
                PrintSummary(report, out_, settings.Verbose);
            }
        }

        CookAndWrite("initial cook");

        using var watcher = new AssetWatcher(source);
        watcher.Changed += ids =>
        {
            string reason = ids.Count == 0 ? "change buffer overflow" : $"{ids.Count} asset(s) changed";
            try
            {
                CookAndWrite(reason);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or WireFormatException)
            {
                Console.Error.WriteLine($"rs-cook: watch recook failed: {ex.Message}");
            }
        };

        ConsoleCancelEventHandler handler = (_, e) =>
        {
            e.Cancel = true;
            stop.Set();
        };
        Console.CancelKeyPress += handler;
        try
        {
            watcher.Start();
            Console.Out.WriteLine($"watching {source} (Ctrl+C to stop)");
            stop.Wait();
        }
        finally
        {
            Console.CancelKeyPress -= handler;
            watcher.Stop();
        }
        Console.Out.WriteLine("watch stopped");
        return ExitOk;
    }

    private static int CmdSelfTest(string[] rest)
    {
        CliArgs a = CliArgs.Parse(rest, HelpOnly, Array.Empty<string>());
        string dir = RequireSingle(a, "selftest", "dir");
        SelfTestSources.Generate(dir);
        Console.Out.WriteLine($"selftest sources written to {Path.GetFullPath(dir)}");
        return ExitOk;
    }

    // ---- helpers ----

    private sealed class CookSettings
    {
        public PlatformProfile Platform = PlatformProfile.Desktop;
        public string? CacheDir;
        public int Jobs = JobScheduler.DefaultWorkerCount;
        public bool Verbose;
    }

    private static CookSettings ReadSettings(CliArgs a)
    {
        var s = new CookSettings { Verbose = a.HasFlag("--verbose") };

        string platformName = a.Get("--platform") ?? "desktop";
        PlatformProfile profile = PlatformProfile.Find(platformName)
            ?? throw new UsageException($"unknown platform '{platformName}' (expected desktop, android or switch)");

        string? compression = a.Get("--compression");
        if (compression != null)
        {
            PakCompression mode = compression switch
            {
                "none" => PakCompression.None,
                "deflate" => PakCompression.Deflate,
                "brotli" => PakCompression.Brotli,
                _ => throw new UsageException($"unknown compression '{compression}' (expected none, deflate or brotli)"),
            };
            profile = new PlatformProfile(profile.Name, mode);
        }
        s.Platform = profile;

        s.CacheDir = a.Get("--cache");

        string? jobsText = a.Get("--jobs");
        if (jobsText != null)
        {
            if (!int.TryParse(jobsText, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int jobs)
                || jobs < 1 || jobs > 256)
            {
                throw new UsageException($"--jobs must be an integer from 1 to 256, got '{jobsText}'");
            }
            s.Jobs = jobs;
        }
        return s;
    }

    private static string RequireSingleSource(CliArgs a, string command)
    {
        string source = RequireSingle(a, command, "sourceRoot");
        if (!Directory.Exists(source))
        {
            throw new DirectoryNotFoundException($"source directory not found: {Path.GetFullPath(source)}");
        }
        return source;
    }

    private static string RequireSingle(CliArgs a, string command, string what)
    {
        if (a.Positional.Count != 1)
        {
            throw new UsageException($"'{command}' expects exactly one <{what}> argument");
        }
        return a.Positional[0];
    }

    private static string RequireOut(CliArgs a)
    {
        string? out_ = a.Get("--out");
        if (out_ == null)
        {
            throw new UsageException("--out <pakPath> is required");
        }
        return out_;
    }

    private static void PrintSummary(CookReport report, string outPath, bool verbose)
    {
        long bytes = 0;
        int cached = 0;
        foreach (CookedAsset asset in report.Assets)
        {
            bytes += asset.Data.Length;
            if (asset.CacheHit)
            {
                cached++;
            }
            if (verbose)
            {
                Console.Out.WriteLine($"  {(asset.CacheHit ? "cached" : "cooked"),-6} {asset.Path}");
            }
        }

        Console.Out.WriteLine(
            $"assets {report.Assets.Count}, cached {cached}, cooked {report.Cooked}, failed {report.Failed}, " +
            $"bytes {bytes}, time {report.Elapsed.TotalSeconds.ToString("F2", System.Globalization.CultureInfo.InvariantCulture)}s -> {outPath}");

        foreach (CookError err in report.Errors)
        {
            Console.Error.WriteLine($"error: {err.Path}: {err.Message}");
        }
    }

    private static string FourCcText(uint fourCc)
    {
        var sb = new StringBuilder(4);
        for (int shift = 0; shift < 32; shift += 8)
        {
            char c = (char)((fourCc >> shift) & 0xFF);
            sb.Append(c >= 0x20 && c < 0x7F ? c : '?');
        }
        return sb.ToString();
    }
}
