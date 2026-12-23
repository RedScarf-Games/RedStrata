using System;

namespace RedStrata.Cook;

/// <summary>Help text for rs-cook. The hidden selftest command is intentionally not listed.</summary>
internal static class Usage
{
    public static void WriteMain(System.IO.TextWriter w)
    {
        w.WriteLine("rs-cook: RedStrata asset cooker");
        w.WriteLine();
        w.WriteLine("Usage:");
        w.WriteLine("  rs-cook cook <sourceRoot> --out <pakPath> [options]");
        w.WriteLine("  rs-cook list <pakPath>");
        w.WriteLine("  rs-cook verify <pakPath>");
        w.WriteLine("  rs-cook watch <sourceRoot> --out <pakPath> [options]");
        w.WriteLine("  rs-cook <command> --help");
        w.WriteLine();
        w.WriteLine("Exit codes: 0 ok, 1 asset errors, 2 usage or IO error.");
    }

    public static void WriteCook(System.IO.TextWriter w)
    {
        w.WriteLine("Usage: rs-cook cook <sourceRoot> --out <pakPath> [options]");
        w.WriteLine("Cooks every recognised source file under <sourceRoot> into a .rspak package.");
        w.WriteLine();
        w.WriteLine("Options:");
        w.WriteLine("  --out <pakPath>        Output package path (required).");
        w.WriteLine("  --platform <name>      desktop | android | switch (default: desktop).");
        w.WriteLine("  --cache <dir>          Incremental cache directory (default: no cache).");
        w.WriteLine("  --jobs <N>             Parallel workers, 1-256 (default: processor-based).");
        w.WriteLine("  --compression <mode>   none | deflate | brotli (default: platform's setting).");
        w.WriteLine("  --verbose              Print every cooked and cached asset.");
        w.WriteLine("  --help                 Show this help.");
    }

    public static void WriteList(System.IO.TextWriter w)
    {
        w.WriteLine("Usage: rs-cook list <pakPath>");
        w.WriteLine("Prints id, type, size, compressed size and path of every entry, sorted by path.");
    }

    public static void WriteVerify(System.IO.TextWriter w)
    {
        w.WriteLine("Usage: rs-cook verify <pakPath>");
        w.WriteLine("Decompresses every entry and checks its content hash. Exit 1 if any entry fails.");
    }

    public static void WriteWatch(System.IO.TextWriter w)
    {
        w.WriteLine("Usage: rs-cook watch <sourceRoot> --out <pakPath> [options]");
        w.WriteLine("Cooks once, then recooks and rewrites the package on every source change. Ctrl+C stops.");
        w.WriteLine();
        w.WriteLine("Options: --platform, --cache, --jobs, --compression, --verbose (as for cook).");
    }
}
