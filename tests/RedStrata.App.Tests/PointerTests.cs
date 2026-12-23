using System;
using RedStrata.App.Touch;
using RedStrata.Platform;
using RedStrata.Testing;

namespace RedStrata.App.Tests;

public sealed class PointerTests
{
    /// <summary>A free cursor over 1000 x 500 pixels with a toolbar of the UI at the bottom, from y = 440.</summary>
    private sealed class MouseRig
    {
        public MouseRig(bool captureMouse = false)
        {
            Window.Width = 1000;
            Window.Height = 500;
            Window.Cursor = (500, 200);
            Input.CaptureMouse = captureMouse;
            Input.Attach(Window, false);
            Input.Touch.Reserve(0, 440, 1000, 60);
            Frame();
        }

        public FakeWindow Window { get; } = new();

        public InputMap Input { get; } = new();

        /// <summary>Without the start and the drag, which have their own tests.</summary>
        public PointerState Pointer => Input.Pointer with { Dragged = false, StartX = 0, StartY = 0 };

        public PointerState Frame(double x, double y)
        {
            Window.Cursor = (x, y);
            return Frame();
        }

        public PointerState Frame()
        {
            Window.PumpEvents();
            Input.BeginFrame(false);
            return Pointer;
        }
    }

    /// <summary>A touch screen of 1000 x 500 pixels at density 1 with the layout for a pointer: only the menu button at 932..988 x 12..68.</summary>
    private sealed class TouchRig
    {
        public TouchRig(bool pointerLayout = true)
        {
            Input.CaptureMouse = false;
            if (pointerLayout)
            {
                Input.Touch.UsePointerLayout();
            }

            Input.Attach(Window, false);
            Input.Touch.Reserve(0, 440, 1000, 60);
            Frame();
        }

        public TouchTests.TouchWindow Window { get; } = new();

        public InputMap Input { get; } = new();

        /// <summary>Without the start and the drag, which have their own tests.</summary>
        public PointerState Pointer => Input.Pointer with { Dragged = false, StartX = 0, StartY = 0 };

        public PointerState Frame(double seconds = 0.02)
        {
            Window.TimeSeconds += seconds;
            Window.PumpEvents();
            Input.BeginFrame(false);
            return Pointer;
        }
    }

    private static void NoMotion(InputMap input) =>
        Assert.Equal((0.0, 0.0, 0.0, 0.0, 0.0), (input.PanX, input.PanY, input.Pinch, input.Turn, input.Tilt));

    [Test]
    public void AMouseClickIsAReleaseWithoutADrag()
    {
        var r = new MouseRig();
        Assert.Equal(new PointerState(500, 200, PointerOver.World, false, false, false), r.Pointer);
        r.Window.Press(MouseButton.Left);
        Assert.Equal(new PointerState(500, 200, PointerOver.World, true, true, false), r.Frame());
        Assert.Equal(new PointerState(502, 201, PointerOver.World, true, false, false), r.Frame(502, 201));
        NoMotion(r.Input);
        r.Window.Release(MouseButton.Left);
        Assert.Equal(new PointerState(502, 201, PointerOver.World, false, false, true), r.Frame());
        Assert.False(r.Frame().Clicked);
        r.Window.Tap(MouseButton.Left); // Down and up within one frame.
        Assert.Equal(new PointerState(502, 201, PointerOver.World, false, true, true), r.Frame());
        Assert.False(r.Frame().Clicked);
    }

    [Test]
    public void AMouseDragPansAndDoesNotClick()
    {
        var r = new MouseRig();
        foreach (MouseButton button in new[] { MouseButton.Left, MouseButton.Middle })
        {
            r.Frame(500, 200);
            NoMotion(r.Input);
            r.Window.Press(button);
            r.Frame();
            r.Frame(520, 200); // Only what is beyond 4 pixels counts.
            Assert.Near(16, r.Input.PanX, 1e-9);
            Assert.Equal(button == MouseButton.Left, r.Pointer.Down);
            r.Frame(500, 190); // Back near the start it is still a drag.
            Assert.Equal((-20.0, -10.0), (r.Input.PanX, r.Input.PanY));
            Assert.Equal(PointerOver.World, r.Frame(500, 470).Over); // Over the toolbar it still belongs to the world.
            Assert.Equal(280.0, r.Input.PanY);
            Assert.Equal(PointerOver.World, r.Frame(500, 600).Over);
            r.Window.Release(button);
            r.Frame(500, 610);
            Assert.Equal(10.0, r.Input.PanY);
            Assert.False(r.Pointer.Clicked || r.Pointer.Down);
            Assert.Equal(PointerOver.World, r.Pointer.Over);
            Assert.Equal(PointerOver.None, r.Frame().Over); // Outside the window.
        }
    }

    [Test]
    public void APressOnTheUiNeverReachesTheWorld()
    {
        var r = new MouseRig();
        Assert.Equal(PointerOver.Ui, r.Frame(300, 450).Over);
        r.Window.Scroll(1);
        r.Frame();
        NoMotion(r.Input);
        Assert.Equal(1.0, r.Input.Wheel);
        foreach (MouseButton button in new[] { MouseButton.Left, MouseButton.Right })
        {
            r.Frame(300, 450);
            r.Window.Press(button);
            Assert.False(r.Frame().Pressed);
            Assert.Equal(new PointerState(300, 100, PointerOver.Ui, false, false, false), r.Frame(300, 100));
            NoMotion(r.Input);
            r.Window.Release(button);
            Assert.False(r.Frame().Clicked);
            Assert.Equal(PointerOver.World, r.Frame().Over);
        }
    }

    [Test]
    public void TheRightButtonTurnsAndOnlyOneButtonDragsAtATime()
    {
        var r = new MouseRig();
        r.Window.Press(MouseButton.Right);
        Assert.False(r.Frame().Pressed);
        r.Frame(490, 200);
        r.Window.Press(MouseButton.Left); // Left out while the right one drags.
        Assert.False(r.Frame(470, 210).Pressed);
        Assert.Near(0.1, r.Input.Turn, 1e-9);
        Assert.Near(0.05, r.Input.Tilt, 1e-9);
        Assert.Equal(0.0, r.Input.PanX);
        r.Window.Release(MouseButton.Right);
        r.Frame();
        r.Frame(400, 200);
        NoMotion(r.Input);
        r.Window.Release(MouseButton.Left);
        Assert.False(r.Frame().Clicked);
    }

    [Test]
    public void AToolCanHaveTheLeftButton()
    {
        var r = new MouseRig();
        r.Input.BindPan(MouseButton.Middle);
        r.Window.Press(MouseButton.Left);
        r.Frame();
        Assert.Equal(new PointerState(540, 230, PointerOver.World, true, false, false), r.Frame(540, 230));
        NoMotion(r.Input);
        r.Window.Release(MouseButton.Left);
        Assert.False(r.Frame().Clicked);
    }

    private static (double, double, double, double, bool, bool) Drag(InputMap input) =>
        (input.Pointer.StartX, input.Pointer.StartY, input.Pointer.X, input.Pointer.Y, input.Pointer.Dragged, input.Pointer.Down);

    [Test]
    public void ALeftDragIsReportedUpToTheRelease()
    {
        foreach (bool pans in new[] { true, false })
        {
            var r = new MouseRig();
            if (!pans)
            {
                r.Input.BindPan(MouseButton.Middle);
            }

            r.Window.Press(MouseButton.Left);
            r.Frame();
            Assert.Equal((500.0, 200.0, 500.0, 200.0, false, true), Drag(r.Input));
            r.Frame(503, 200);
            Assert.False(r.Input.Pointer.Dragged);
            r.Frame(530, 200);
            Assert.Equal((500.0, 200.0, 530.0, 200.0, true, true), Drag(r.Input));
            Assert.Equal(pans, r.Input.PanX != 0);
            r.Window.Release(MouseButton.Left);
            r.Frame(560, 210);
            Assert.Equal((500.0, 200.0, 560.0, 210.0, true, false), Drag(r.Input));
            r.Frame();
            Assert.False(r.Input.Pointer.Dragged);

            r.Window.Press(MouseButton.Left); // A flick that is over in the next frame is not lost.
            r.Frame();
            r.Window.Release(MouseButton.Left);
            r.Frame(100, 100);
            Assert.Equal((560.0, 210.0, 100.0, 100.0, true, false), Drag(r.Input));

            r.Window.Press(MouseButton.Right);
            r.Frame();
            r.Frame(200, 100);
            Assert.False(r.Input.Pointer.Dragged);
            r.Window.Release(MouseButton.Right);
            r.Frame(300, 470); // From the toolbar.
            r.Window.Press(MouseButton.Left);
            r.Frame();
            r.Frame(300, 100);
            Assert.False(r.Input.Pointer.Dragged);
            r.Window.Release(MouseButton.Left);
            r.Frame(500, 200);

            r.Window.Press(MouseButton.Left);
            r.Frame();
            r.Frame(600, 200);
            r.Input.MenuOpen = true;
            Assert.False(r.Input.Pointer.Dragged);
        }
    }

    [Test]
    public void OneFingerCanBelongToATool()
    {
        var r = new TouchRig();
        r.Input.BindPan(MouseButton.Middle);
        r.Window.Down(1, 200, 300);
        r.Frame();
        Assert.Equal((200.0, 300.0, 200.0, 300.0, false, true), Drag(r.Input));
        r.Window.Move(1, 240, 300);
        r.Frame();
        Assert.Equal((200.0, 300.0, 240.0, 300.0, true, true), Drag(r.Input));
        NoMotion(r.Input);
        r.Window.Move(1, 260, 300);
        r.Window.Up(1);
        r.Frame();
        Assert.Equal((200.0, 300.0, 260.0, 300.0, true, false), Drag(r.Input));
        r.Frame();
        Assert.False(r.Input.Pointer.Dragged);
        r.Window.Down(1, 200, 300);
        r.Frame();
        r.Window.Up(1);
        Assert.True(r.Frame().Clicked);
    }

    [Test]
    public void APinchStaysOutOfTheTool()
    {
        foreach (bool dragFirst in new[] { false, true })
        {
            var r = new TouchRig();
            r.Input.BindPan(MouseButton.Middle);
            r.Window.Down(1, 300, 200);
            r.Frame();
            r.Window.Move(1, dragFirst ? 330 : 305, 200);
            r.Frame();
            Assert.Equal(dragFirst, r.Input.Pointer.Dragged);
            r.Window.Down(2, 500, 200);
            r.Frame();
            Assert.False(r.Input.Pointer.Dragged);
            r.Window.Move(1, 260, 200);
            r.Window.Move(2, 600, 200);
            r.Frame();
            Assert.True(r.Input.Pinch > 0 && r.Input.PanX != 0 && !r.Input.Pointer.Dragged); // Two fingers always pan.
            r.Window.Up(2);
            r.Frame();
            r.Window.Move(1, 100, 200); // The finger that is left neither pans nor works.
            r.Frame();
            NoMotion(r.Input);
            Assert.False(r.Input.Pointer.Dragged);
            r.Window.Up(1);
            Assert.False(r.Frame().Clicked || r.Input.Pointer.Dragged);
        }
    }

    [Test]
    public void TheWheelPinchesOverTheWorld()
    {
        var r = new MouseRig();
        r.Window.Scroll(-2);
        r.Frame();
        Assert.Equal(-0.5, r.Input.Pinch);
        r.Frame();
        Assert.Equal(0.0, r.Input.Pinch);
    }

    [Test]
    public void MenusFocusAndSuspensionEndADragWithoutAClick()
    {
        Action<MouseRig>[] interruptions =
        [
            static r => { r.Input.MenuOpen = true; Assert.Equal(PointerOver.Ui, r.Pointer.Over); r.Frame(); r.Input.MenuOpen = false; },
            static r => { r.Window.SetFocus(false); Assert.Equal(PointerOver.None, r.Frame().Over); r.Window.SetFocus(true); },
            static r => r.Input.ReleaseAll(),
            static r => { r.Input.CaptureMouse = true; Assert.Equal(PointerOver.None, r.Pointer.Over); r.Input.CaptureMouse = false; },
        ];
        foreach (Action<MouseRig> interrupt in interruptions)
        {
            foreach (int x in new[] { 500, 540 })
            {
                var r = new MouseRig();
                r.Window.Press(MouseButton.Left);
                r.Frame();
                r.Frame(x, 200);
                interrupt(r);
                Assert.False(r.Pointer.Down);
                NoMotion(r.Input);
                r.Frame(x + 50, 200);
                NoMotion(r.Input);
                r.Window.Release(MouseButton.Left);
                Assert.False(r.Frame().Clicked);
                r.Window.Tap(MouseButton.Left);
                Assert.True(r.Frame().Clicked);
            }
        }
    }

    [Test]
    public void AGameThatLooksAroundHasNoPointer()
    {
        var r = new MouseRig(captureMouse: true);
        Assert.True(r.Input.MouseCaptured);
        r.Window.Press(MouseButton.Left);
        r.Window.Scroll(1);
        r.Window.Move(30, 0);
        r.Frame(600, 300);
        Assert.Equal((PointerOver.None, false, false), (r.Pointer.Over, r.Pointer.Down, r.Pointer.Pressed));
        NoMotion(r.Input);
        Assert.Equal((30.0, 1.0), (r.Input.LookX, r.Input.Wheel));
    }

    [Test]
    public void ATapClicksWhereTheFingerCameDown()
    {
        var r = new TouchRig();
        Assert.Equal(PointerOver.None, r.Pointer.Over);
        r.Window.Down(1, 200, 300); // Where the stick would be.
        Assert.Equal(new PointerState(200, 300, PointerOver.World, true, true, false), r.Frame());
        Assert.True(r.Window.Claimed(1));
        r.Window.Move(1, 205, 303);
        Assert.False(r.Frame(1).Clicked); // However long it takes: no button is on the hold.
        r.Window.Up(1);
        Assert.Equal(new PointerState(200, 300, PointerOver.World, false, false, true), r.Frame());
        NoMotion(r.Input);
        Assert.Equal(new PointerState(200, 300, PointerOver.None, false, false, false), r.Frame());
        r.Window.Down(1, 200, 300);
        r.Frame();
        r.Window.Cancel(1);
        Assert.False(r.Frame().Clicked);
    }

    [Test]
    public void OneFingerPansLikeTheMouse()
    {
        var r = new TouchRig();
        r.Window.Down(1, 200, 300);
        r.Frame();
        r.Window.Move(1, 230, 300);
        r.Frame();
        Assert.Near(20, r.Input.PanX, 1e-5); // Beyond the 10 dp that a tap may move.
        r.Window.Move(1, 230, 260);
        r.Frame();
        Assert.Equal((0.0, -40.0), (r.Input.PanX, r.Input.PanY));
        r.Window.Move(1, 200, 300);
        r.Window.Up(1);
        Assert.Equal(PointerOver.World, r.Frame().Over);
        Assert.False(r.Pointer.Clicked || r.Pointer.Down);
        Assert.Equal((-30.0, 40.0), (r.Input.PanX, r.Input.PanY));
        r.Frame();
        NoMotion(r.Input);
    }

    [Test]
    public void AFingerOnAButtonOrTheUiNeverMovesTheCamera()
    {
        foreach ((float x, float y) in new[] { (960f, 40f), (500f, 470f) })
        {
            var r = new TouchRig();
            r.Window.Down(1, x, y);
            r.Frame();
            r.Window.Move(1, 500, 200);
            Assert.Equal(PointerOver.None, r.Frame().Over);
            NoMotion(r.Input);

            r.Window.Down(2, 300, 200); // One finger on the world, so it pans and does not pinch.
            r.Frame();
            r.Window.Move(1, 700, 200);
            r.Window.Move(2, 300, 240);
            r.Frame();
            Assert.Equal((0.0, 30.0, 0.0), (r.Input.PanX, r.Input.PanY, r.Input.Pinch));
            r.Window.Up(1);
            Assert.False(r.Frame().Clicked);
        }
    }

    [Test]
    public void TwoFingersPinchAroundTheirMiddleAndNeverClick()
    {
        var r = new TouchRig();
        r.Window.Down(1, 400, 200);
        r.Frame();
        r.Window.Down(2, 500, 200);
        Assert.Equal(new PointerState(450, 200, PointerOver.World, true, false, false), r.Frame());
        r.Window.Move(2, 505, 200);
        r.Frame();
        NoMotion(r.Input); // Too little to mean anything.
        r.Window.Move(1, 300, 200);
        r.Window.Move(2, 500, 200);
        r.Frame();
        Assert.Near(Math.Log2(200 / 105.0), r.Input.Pinch, 1e-6);
        Assert.Near(-52.5, r.Input.PanX, 1e-6);
        Assert.Equal(400.0, r.Pointer.X);

        r.Window.Move(1, 350, 200);
        r.Window.Move(2, 450, 200);
        r.Frame();
        Assert.Near(-1, r.Input.Pinch, 1e-6);
        Assert.Equal((0.0, 0.0), (r.Input.PanX, r.Input.Turn));

        r.Window.Up(2); // The other finger goes on without a jump, and its end is no click.
        r.Frame();
        NoMotion(r.Input);
        r.Window.Move(1, 353, 200);
        r.Frame();
        Assert.Equal((3.0, 0.0), (r.Input.PanX, r.Input.Pinch));
        r.Window.Up(1);
        Assert.False(r.Frame().Clicked);
    }

    [Test]
    public void ATapWithTwoFingersDoesNothing()
    {
        var r = new TouchRig(pointerLayout: false);
        InputAction tap = r.Input.Bind(MouseButton.Right), hold = r.Input.Bind(MouseButton.Left);
        r.Window.Down(1, 500, 200);
        r.Window.Down(2, 600, 200);
        Assert.False(r.Frame().Pressed);
        r.Window.Up(1);
        Assert.False(r.Frame(0.5).Clicked);
        r.Window.Up(2);
        Assert.False(r.Frame(0.5).Clicked || tap.Pressed || hold.Held);
        NoMotion(r.Input);
    }

    [Test]
    public void FastTapsOfTwoFingersAllClick()
    {
        // The first finger is on the menu button, so that the later ones do not get the slots in the order they came.
        foreach (bool slotFree in new[] { false, true })
        {
            var r = new TouchRig();
            if (slotFree)
            {
                r.Window.Down(9, 960, 40);
                r.Frame();
            }

            r.Window.Down(1, 300, 200);
            r.Frame();
            if (slotFree)
            {
                r.Window.Up(9);
                r.Frame();
            }

            r.Window.Up(1);
            r.Window.Down(2, 600, 250); // Lands in the frame in which the first one is lifted.
            Assert.Equal(new PointerState(300, 200, PointerOver.World, false, false, true), r.Frame());
            Assert.Equal(new PointerState(600, 250, PointerOver.World, true, true, false), r.Frame());
            r.Window.Up(2);
            r.Window.Down(3, 700, 100);
            Assert.Equal(new PointerState(600, 250, PointerOver.World, false, false, true), r.Frame());
            r.Window.Up(3); // It is gone before its turn comes.
            Assert.Equal(new PointerState(700, 100, PointerOver.World, false, true, true), r.Frame());
            Assert.Equal(PointerOver.None, r.Frame().Over);
        }
    }

    [Test]
    public void AFingerOfAPinchCanBeReplacedInOneFrame()
    {
        var r = new TouchRig();
        r.Window.Down(9, 960, 40);
        r.Frame();
        r.Window.Down(1, 300, 200);
        r.Window.Down(2, 500, 200);
        r.Frame();
        r.Window.Up(9);
        r.Frame();
        r.Window.Up(2);
        r.Window.Down(3, 600, 200);
        r.Frame();
        Assert.True(r.Window.Claimed(3));
        r.Frame();
        Assert.Equal(new PointerState(450, 200, PointerOver.World, true, false, false), r.Pointer);
        NoMotion(r.Input);
        r.Window.Move(3, 900, 200);
        r.Frame();
        Assert.Near(1, r.Input.Pinch, 1e-6);
    }

    [Test]
    public void AfterAPairThatRestedAFingerStillHasToMoveClearly()
    {
        var r = new TouchRig();
        r.Window.Down(1, 300, 200);
        r.Window.Down(2, 500, 200);
        r.Frame();
        r.Window.Up(2);
        r.Frame();
        r.Window.Move(1, 303, 200);
        r.Frame();
        NoMotion(r.Input);
        r.Window.Down(2, 500, 200);
        r.Frame();
        r.Window.Move(1, 306, 200);
        r.Frame();
        NoMotion(r.Input);
        r.Window.Cancel(2);
        Assert.Equal(new PointerState(306, 200, PointerOver.World, true, false, false), r.Frame());
        r.Window.Up(1);
        Assert.False(r.Frame().Clicked);
    }

    [Test]
    public void TwoFingersTurnOnlyAfterAClearAngle()
    {
        var r = new TouchRig();
        r.Window.Down(1, 400, 200);
        r.Window.Down(2, 600, 200);
        r.Frame();
        double turned = 0;
        for (int i = 1; i <= 20; i++)
        {
            (double sin, double cos) = Math.SinCos(i * 0.05);
            r.Window.Move(1, (float)(500 - (100 * cos)), (float)(200 - (100 * sin)));
            r.Window.Move(2, (float)(500 + (100 * cos)), (float)(200 + (100 * sin)));
            r.Frame();
            Assert.True(i > 2 || r.Input.Turn == 0);
            Assert.Near(0, r.Input.Pinch, 1e-5);
            Assert.Near(0, r.Input.PanX, 1e-3);
            turned += r.Input.Turn;
        }

        Assert.True(turned > 0.7 && turned < 0.85, $"{turned}"); // Clockwise on the screen is positive.
    }

    [Test]
    public void AThirdFingerAndAFingerFromAMenuAreLeftOut()
    {
        var r = new TouchRig();
        r.Window.Down(1, 300, 200);
        r.Window.Down(2, 500, 200);
        r.Window.Down(3, 700, 200);
        r.Frame();
        Assert.False(r.Window.Claimed(3));
        r.Window.Move(3, 800, 300);
        r.Frame();
        NoMotion(r.Input);

        r.Input.MenuOpen = true;
        r.Frame();
        r.Input.MenuOpen = false;
        r.Window.Move(1, 200, 200);
        Assert.Equal(PointerOver.None, r.Frame().Over);
        NoMotion(r.Input);
        r.Window.Up(1);
        Assert.False(r.Frame().Clicked);
    }

    [Test]
    public void AFingerThatHoldsAButtonDrawsAndDoesNotPan()
    {
        var r = new TouchRig();
        r.Input.Touch.SetLook(null, MouseButton.Left);
        InputAction dig = r.Input.Bind(MouseButton.Left);
        r.Window.Down(1, 500, 200);
        r.Frame();
        Assert.False(dig.Held);
        r.Frame(0.3);
        Assert.True(dig.Pressed && dig.Held);
        r.Window.Move(1, 600, 200);
        Assert.Equal(new PointerState(600, 200, PointerOver.World, true, false, false), r.Frame());
        Assert.True(dig.Held);
        NoMotion(r.Input);
        r.Window.Down(2, 700, 200); // A second finger ends it.
        r.Frame();
        Assert.False(dig.Held);
        r.Window.Up(1);
        r.Window.Up(2);
        Assert.False(r.Frame().Clicked);
    }

    [Test]
    public void ThePointerLayoutHasNoStickAndNoJump()
    {
        var r = new TouchRig();
        InputAction jump = r.Input.Bind(Key.Space), ahead = r.Input.Bind(Key.W), right = r.Input.Bind(MouseButton.Right);
        InputAction menu = r.Input.BindAlways(Key.Escape);
        r.Window.Down(1, 924, 408);
        r.Frame();
        r.Window.Move(1, 924, 300);
        r.Frame();
        Assert.False(jump.Held || ahead.Held);
        Assert.True(r.Input.PanY < 0);
        r.Window.Up(1);
        r.Frame();
        r.Window.Down(1, 100, 200);
        r.Frame();
        r.Window.Up(1);
        r.Frame();
        Assert.False(right.Pressed);
        r.Window.Down(1, 960, 40);
        Assert.Equal(PointerOver.None, r.Frame().Over);
        Assert.True(menu.Pressed);
    }

    [Test]
    public void AWalkerWithAFreeCursorKeepsTheStick()
    {
        var r = new TouchRig(pointerLayout: false);
        InputAction ahead = r.Input.Bind(Key.W);
        r.Window.Down(1, 200, 300);
        r.Window.Down(2, 600, 200);
        r.Frame();
        r.Window.Move(1, 200, 240);
        r.Window.Move(2, 640, 200);
        r.Frame();
        Assert.True(ahead.Held);
        Assert.Near(30, r.Input.PanX, 1e-5);
        Assert.Equal(0.0, r.Input.Pinch);
    }
}
