using RedStrata.Content.Localization;
using RedStrata.Testing;

namespace RedStrata.Content.Tests;

/// <summary>Tests for message formatting and locale fallback.</summary>
public sealed class LocalizationTests
{
    [Test]
    public void PositionalPlaceholdersAreReplaced()
    {
        Assert.Equal("Hi Ann, 3 items", MessageFormat.Format("Hi {0}, {1} items", ["Ann", "3"]));
    }

    [Test]
    public void EscapedBracesAreLiteral()
    {
        Assert.Equal("{x} 1", MessageFormat.Format("{{x}} {0}", ["1"]));
    }

    [Test]
    public void UnknownPlaceholderIsLeftAsIs()
    {
        Assert.Equal("a {9} b", MessageFormat.Format("a {9} b", ["x"]));
    }

    [Test]
    public void NamedPlaceholdersAreReplaced()
    {
        string text = MessageFormat.FormatNamed("Lv {level} {name}", [("level", "5"), ("name", "Kit")]);
        Assert.Equal("Lv 5 Kit", text);
    }

    [Test]
    public void LocaleFallsBackToLanguageThenDefault()
    {
        var loc = new Localizer();
        loc.AddEntry("en", "menu.play", "Play");
        loc.AddEntry("de", "menu.play", "Spielen");
        Assert.Equal("Spielen", loc.Get("de-AT", "menu.play"));
        Assert.Equal("Play", loc.Get("fr", "menu.play"));
    }

    [Test]
    public void MissingKeysAreRecorded()
    {
        var loc = new Localizer();
        loc.AddEntry("en", "known", "ok");
        Assert.Equal("nope", loc.Get("en", "nope"));
        Assert.Equal(1, loc.MissingKeys.Count);
        Assert.Equal("nope", loc.MissingKeys[0]);
    }

    [Test]
    public void FormatUsesLocalizedPattern()
    {
        var loc = new Localizer();
        loc.AddEntry("en", "greet", "Hello {0}");
        Assert.Equal("Hello Ann", loc.Format("en", "greet", ["Ann"]));
    }
}
