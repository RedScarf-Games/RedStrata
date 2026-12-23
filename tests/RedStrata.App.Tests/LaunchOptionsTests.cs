using System;
using RedStrata.Testing;

namespace RedStrata.App.Tests;

public sealed class LaunchOptionsTests
{
    private static string Parse(params string[] args) =>
        LaunchOptions.TryParse(args, new GameSettings { SaveDirectory = "default" }, out LaunchOptions o, out string error)
            ? FormattableString.Invariant($"{o.SaveDirectory} {o.Seconds} {o.ScreenshotPath}").TrimEnd() + (o.Show ? " shown" : "") + error
            : $"error: {error} {o.SaveDirectory} {o.Seconds}";

    [Test]
    public void ValidForms()
    {
        Assert.Equal("default 0", Parse());
        Assert.Equal("my saves 0", Parse("--save", "my saves"));
        Assert.Equal("default 1", Parse("--seconds", "1"));
        Assert.Equal("default 2.5", Parse("--seconds", "2.5"));
        Assert.Equal("default 3600", Parse("--seconds", "3600"));
        Assert.Equal("default 0 a/b.bmp", Parse("--screenshot", "a/b.bmp"));
        Assert.Equal("default 0 A.PNG", Parse("--screenshot", "A.PNG"));
        Assert.Equal("default 0 shown", Parse("--show"));
        Assert.Equal("a 5 shown", Parse("--save", "a", "--show", "--seconds", "5"));
        Assert.Equal("a 5 shown", Parse("--show", "--save", "a", "--seconds", "5", "--show"));
        Assert.Equal("c 5 x.bmp", Parse("--screenshot", "x.bmp", "--seconds", "5", "--save", "b", "--save", "c"));
    }

    [Test]
    public void Errors()
    {
        foreach (string name in new[] { "--save", "--seconds", "--screenshot" })
        {
            Assert.Equal($"error: {name} needs a value. default 0", Parse(name));
            Assert.Equal($"error: {name} needs a value. default 0", Parse(name, " "));
            Assert.Equal($"error: {name} needs a value. default 0", Parse("--save", "x", name, "--seconds", "5"));
        }

        Assert.Equal("error: Unknown option '5'. default 0", Parse("--show", "5"));
        Assert.Equal("error: --save needs a value. default 0", Parse("--save", "--show"));

        foreach (string seconds in new[] { "0", "0.99", "3600.5", "-5", "NaN", "Infinity", "1e3", "2,5", "five", "99999999999999999999999" })
        {
            Assert.Equal($"error: --seconds must be 1 to 3600, not '{seconds}'. default 0", Parse("--save", "x", "--seconds", seconds));
        }

        foreach (string path in new[] { "x", "x.jpg", "png", "x.png/", "x.png.tga" })
        {
            Assert.Equal($"error: --screenshot needs a .png or .bmp file, not '{path}'. default 0", Parse("--screenshot", path));
        }

        foreach (string name in new[] { "--Save", "-save", "save", "", "--save=x", "--help" })
        {
            Assert.Equal($"error: Unknown option '{name}'. default 0", Parse(name, "x"));
        }
    }

    private static readonly LaunchOption Join = new("--join", "address:port", "Plays on a server."), Peaceful = new("--no-foes2", null, "No foes.");
    private static readonly GameSettings Own = new() { SaveDirectory = "default", Options = [Join, Peaceful] };

    private static string ParseOwn(params string[] args) => LaunchOptions.TryParse(args, Own, out LaunchOptions o, out string error)
        ? $"{o.SaveDirectory} {o.ValueOf(Join) ?? "-"} {o.Has(Join)} {o.Has(Peaceful)} '{o.ValueOf(Peaceful)}'"
        : $"error: {error} {o.Has(Join)}";

    [Test]
    public void OptionsOfTheGame()
    {
        Assert.Equal("default - False False ''", ParseOwn());
        Assert.Equal("x 10.0.0.1:7777 True True ''", ParseOwn("--no-foes2", "--join", "10.0.0.1:7777", "--save", "x"));
        Assert.Equal("x b True False ''", ParseOwn("--join", "a", "--save", "x", "--join", "b"));
        Assert.Equal("error: --join needs a value. False", ParseOwn("--join"));
        Assert.Equal("error: --join needs a value. False", ParseOwn("--join", "--save", "x"));
        Assert.Equal("error: Unknown option 'yes'. False", ParseOwn("--join", "a", "--no-foes2", "yes"));
        Assert.Equal("error: Unknown option '--other'. False", ParseOwn("--other", "a"));
        Assert.Equal("error: Unknown option '--join'. default 0", Parse("--join", "a")); // Another game does not have it.
        Assert.True(LaunchOptions.Usage(Own).EndsWith("[--show] [--join <address:port>] [--no-foes2]\n  --join <address:port>: Plays on a server.\n  --no-foes2: No foes.",
            StringComparison.Ordinal), LaunchOptions.Usage(Own));
    }

    [Test]
    public void AStartFromCodeHasThemToo()
    {
        var plain = new LaunchOptions { SaveDirectory = "x", Seconds = 3 };
        LaunchOptions joined = plain.With(Join, "a").With(Peaceful), other = joined.With(Join, "b") with { Show = true };
        Assert.Equal("False a b True 3 x", $"{plain.Has(Join)} {joined.ValueOf(Join)} {other.ValueOf(Join)} {other.Has(Peaceful)} {other.Seconds} {other.SaveDirectory}");
        Assert.Throws<ArgumentException>(() => plain.With(Join));
        Assert.Throws<ArgumentException>(() => plain.With(Join, " "));
        Assert.Throws<ArgumentException>(() => plain.With(Peaceful, "x"));
    }

    [Test]
    public void BadOptionsOfTheGameAreRefused()
    {
        foreach (string name in new[] { "", "join", "-join", "--", "--Join", "--jo in", "--join-", "---join", "--a--b", "--join=x" })
        {
            Assert.Throws<ArgumentException>(() => new LaunchOption(name, null, "Help."));
        }

        Assert.Throws<ArgumentException>(() => new LaunchOption("--a", " ", "Help."));
        Assert.Throws<ArgumentException>(() => new LaunchOption("--a", null, ""));
        Assert.Throws<ArgumentException>(() => new GameSettings { Options = [Join, new LaunchOption("--join", null, "Again.")] });
        Assert.Throws<ArgumentException>(() => new GameSettings { Options = [new LaunchOption("--show", null, "Taken.")] });
        Assert.Throws<ArgumentNullException>(() => new GameSettings { Options = null! });
    }

    [Test]
    public void ValuesSetByAGameAreCheckedToo()
    {
        var options = new LaunchOptions { SaveDirectory = "x", Seconds = 0.5 };
        Assert.Throws<ArgumentException>(() => _ = options with { SaveDirectory = "" });
        Assert.Throws<ArgumentException>(() => _ = options with { ScreenshotPath = " " });
        Assert.Throws<ArgumentException>(() => _ = options with { ScreenshotPath = "x.jpg" });
        Assert.Throws<ArgumentOutOfRangeException>(() => _ = options with { Seconds = -1 });
        Assert.Throws<ArgumentOutOfRangeException>(() => _ = options with { Seconds = double.NaN });
        Assert.Null((options with { ScreenshotPath = null }).ScreenshotPath);
    }
}
