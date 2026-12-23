using System;
using System.Linq;
using RedStrata.Render.GL.Tests;
using RedStrata.Testing;

namespace RedStrata.UI.Tests;

public sealed class TextFieldTests
{
    private const string Smile = "\ud83d\ude00";

    /// <summary>One field at (100, 100), 200 units wide.</summary>
    private sealed class Field
    {
        private readonly int _maxLength;

        public Field(int maxLength = 64, string text = "", string? clipboard = null)
        {
            _maxLength = maxLength;
            Text = text;
            Rig = new UiRig(clipboard: new FakeClipboard { Text = clipboard });
        }

        public UiRig Rig { get; }

        public string Text { get; set; }

        public bool Changed { get; private set; }

        public void Draw()
        {
            string text = Text;
            Changed = Rig.Ui.TextField("f", ref text, _maxLength, 100, 100, 200, "Name");
            Text = text;
        }

        /// <summary>Clicks before the character with this index; far right by default.</summary>
        public Field Focus(int index = 1000)
        {
            Rig.Click(Math.Min(106 + (index * 16), 299), 110, Draw);
            return this;
        }

        public Field Send(UiInput input)
        {
            Rig.Frame(Draw, input);
            return this;
        }

        public Field Type(string typed) => Send(new UiInput { Typed = typed });
    }

    [Test]
    public void TypingNeedsTheFocus()
    {
        var f = new Field();
        f.Type("a");
        Assert.Equal("", f.Text);
        Assert.Equal("Name", f.Rig.Written());
        f.Focus();
        Assert.True(f.Rig.Ui.IsTyping);
        f.Type("Привет, ").Type("Ёж");
        Assert.True(f.Changed);
        Assert.Equal("Привет, Ёж", f.Text);
        f.Send(default);
        Assert.False(f.Changed);
        f.Rig.Click(10, 10, f.Draw);
        Assert.False(f.Rig.Ui.IsTyping);
        f.Type("x");
        Assert.Equal("Привет, Ёж", f.Text);
    }

    [Test]
    public void TypingAndPastingRespectTheLimit()
    {
        var f = new Field(8, clipboard: "Привет, Ёж").Focus();
        f.Send(new UiInput { Paste = true });
        Assert.Equal("Привет, ", f.Text);
        f.Type("Ё");
        Assert.Equal("Привет, ", f.Text);
        Assert.False(f.Changed);
        f.Type("\b\bЁж");
        Assert.Equal("ПриветЁж", f.Text);

        f = new Field(10, clipboard: "Привет, Ёж").Focus();
        f.Send(new UiInput { Paste = true });
        Assert.Equal("Привет, Ёж", f.Text);

        // Longer than the limit to begin with: it can only shrink.
        f = new Field(2, "abcd").Focus();
        f.Type("x\b");
        Assert.Equal("abc", f.Text);
    }

    [Test]
    public void ControlCharactersAreLeftOut()
    {
        var f = new Field(clipboard: "a\tb\r\nc\u0085d").Focus();
        f.Send(new UiInput { Paste = true });
        f.Type("\r\u001b!");
        Assert.Equal("abcd!", f.Text);
    }

    [Test]
    public void SurrogatePairsStayWhole()
    {
        var f = new Field(3).Focus();
        f.Type("ab" + Smile + "c"); // No room for the pair, and nothing after it.
        Assert.Equal("ab", f.Text);
        f.Type("\b" + Smile[0]);
        Assert.Equal("a", f.Text);
        f.Type(Smile[1..]); // The second half came with the next frame.
        Assert.Equal("a" + Smile, f.Text);
        f.Send(new UiInput { Left = true });
        f.Type("\b");
        Assert.Equal(Smile, f.Text);
        f.Send(new UiInput { Delete = true });
        Assert.Equal("", f.Text);
        f.Type("" + Smile[1] + Smile[0] + "x" + Smile[1]);
        Assert.Equal("x", f.Text);
        f = new Field(4, clipboard: "abc" + Smile + "d").Focus();
        f.Send(new UiInput { Paste = true });
        Assert.Equal("abc", f.Text);
    }

    [Test]
    public void TheCaretMoves()
    {
        var f = new Field(text: "abcd").Focus();
        f.Send(new UiInput { Home = true }).Type("1");
        f.Send(new UiInput { Right = true }).Type("2");
        f.Send(new UiInput { End = true }).Type("3");
        f.Send(new UiInput { Left = true }).Type("4");
        Assert.Equal("1a2bcd43", f.Text);
        f.Focus(2).Type("|"); // Between "1a" and "2".
        Assert.Equal("1a|2bcd43", f.Text);
        f.Send(new UiInput { Delete = true });
        Assert.Equal("1a|bcd43", f.Text);
        f.Text = "z"; // The game changed it.
        f.Type("!");
        Assert.Equal("z!", f.Text);
        f.Send(new UiInput { End = true });
        f.Send(new UiInput { Delete = true, Right = true });
        f.Send(new UiInput { Home = true });
        f.Type("\b");
        Assert.Equal("z!", f.Text);
    }

    [Test]
    public void LongTextScrollsWithTheCaret()
    {
        var f = new Field(text: "abcdefghijklmnopqrstuvwxyz").Focus();
        f.Send(new UiInput { End = true });
        Assert.True(f.Rig.Written().EndsWith("xyz", StringComparison.Ordinal), f.Rig.Written());
        Assert.False(f.Rig.Written().Contains('a'));
        FakeGl.Quad[] glyphs = f.Rig.Quads.Where(q => !q.IsFlat).ToArray();
        Assert.True(glyphs.All(q => q.X >= 106 && q.X + q.W <= 296));
        f.Send(new UiInput { Home = true });
        Assert.True(f.Rig.Written().StartsWith("abc", StringComparison.Ordinal), f.Rig.Written());
    }

    [Test]
    public void BackOnlyLeavesTheField()
    {
        var f = new Field().Focus();
        f.Rig.Frame(() =>
        {
            Assert.False(f.Rig.Ui.BackPressed);
            f.Draw();
        }, new UiInput { Back = true, Typed = "x" });
        Assert.False(f.Rig.Ui.IsTyping);
        Assert.Equal("", f.Text);
        f.Rig.Frame(() => Assert.True(f.Rig.Ui.BackPressed), new UiInput { Back = true });
    }

    [Test]
    public void AFieldThatIsGoneLosesTheFocus()
    {
        var f = new Field().Focus();
        f.Rig.Frame(() => { });
        f.Rig.Frame(() => { });
        Assert.False(f.Rig.Ui.IsTyping);
    }

    [Test]
    public void AClickMovesTheFocusToAnotherField()
    {
        foreach (bool swap in new[] { false, true })
        {
            var r = new UiRig();
            string a = "", b = "";
            void Draw()
            {
                if (swap)
                {
                    r.Ui.TextField("b", ref b, 9, 0, 50, 100);
                }

                r.Ui.TextField("a", ref a, 9, 0, 0, 100);
                if (!swap)
                {
                    r.Ui.TextField("b", ref b, 9, 0, 50, 100);
                }
            }

            r.Click(50, 10, Draw);
            r.Frame(Draw, new UiInput { Typed = "1" });
            r.Click(50, 60, Draw);
            r.Frame(Draw, new UiInput { Typed = "2" });
            Assert.Equal(("1", "2"), (a, b));
        }
    }

    [Test]
    public void AFieldInsideAClipKeepsTheClip()
    {
        var r = new UiRig();
        string text = "abcdef";
        r.Frame(() =>
        {
            r.Ui.Clip(0, 0, 50, 100);
            r.Ui.TextField("t", ref text, 9, 0, 0, 200);
            r.Ui.Rect(0, 60, 200, 10, 0xffffffff);
        });
        Assert.True(r.Quads.All(q => q.X + q.W <= 50));
        Assert.Equal(50f, r.Quads[^1].W);
    }
}
