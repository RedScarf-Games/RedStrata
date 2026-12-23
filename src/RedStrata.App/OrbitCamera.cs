using System;
using RedStrata.Core.Mathematics;
using RedStrata.Render.GL;

namespace RedStrata.App;

/// <summary>
/// A camera that looks at a point of the world from a distance, for games seen from above. <see cref="Control"/> moves it with the mouse or the
/// fingers, <see cref="Update"/> smooths it, <see cref="ToCamera"/> gives the view. Angles are those of <see cref="Camera"/>.
/// <para>
/// The properties are the goal. What is shown follows within about three times <see cref="Smoothing"/>. Until the first <see cref="Update"/>, and
/// after <see cref="Snap"/>, it is at the goal. Time comes only from <see cref="Update"/>, and the length of the frames makes no difference.
/// </para>
/// </summary>
public sealed class OrbitCamera
{
    /// <summary>A ray that meets the ground farther away than this, in distances, is not used: near the horizon a pixel is a long way.</summary>
    private const double Reach = 6;

    /// <summary>Metres of land above the focus that an orthographic view does not cut off.</summary>
    private const double OrthoRelief = 128;

    /// <summary>Seconds in which the view follows the height of the ground; nine tenths of a step take about four times as long.</summary>
    private const double GroundSmoothing = 0.15;

    private struct View
    {
        public Double3 Focus;
        public double Yaw;
        public double Pitch;
        public double Distance;
    }

    private View _goal = new() { Pitch = -Math.PI / 4, Distance = 40 };
    private View _shown;

    /// <summary>
    /// The part of the way from the shown focus to the goal that the game asked for. The rest belongs to a zoom, and the next zoom replaces it.
    /// </summary>
    private Double3 _glide;

    /// <summary><see cref="_shown"/> counts.</summary>
    private bool _started;
    private double _minPitch = -Math.PI / 2;
    private double _maxPitch = -Math.PI / 18;
    private double _minDistance = 4;
    private double _maxDistance = 200;
    private Double3 _minFocus = new(double.NegativeInfinity, double.NegativeInfinity, double.NegativeInfinity);
    private Double3 _maxFocus = new(double.PositiveInfinity, double.PositiveInfinity, double.PositiveInfinity);
    private double _fovY = Math.PI / 4;
    private double _smoothing = 0.08;
    private Func<double, double, double?>? _groundHeight;

    /// <summary>Metres per second at which the shown focus rises after the ground.</summary>
    private double _rise;

    /// <summary>The shown focus stands on known ground. Until then the first height is taken at once.</summary>
    private bool _grounded;

    /// <summary>
    /// The point in the middle of the view. Dragging moves it level; its height is that of <see cref="GroundHeight"/>, or without that function
    /// what the game sets.
    /// </summary>
    public Double3 Focus
    {
        get => _goal.Focus;
        set
        {
            Finite(value.X + value.Y + value.Z, nameof(value));
            Double3 focus = ClampFocus(value);
            _glide += focus - _goal.Focus;
            _goal.Focus = focus;
        }
    }

    /// <summary>Radians, without full turns. A new value is reached the short way round.</summary>
    public double Yaw
    {
        get => _goal.Yaw;
        set
        {
            double from = _started ? _shown.Yaw : 0;
            _goal.Yaw = from + Math.IEEERemainder(Finite(value, nameof(value)) - from, Math.Tau);
        }
    }

    /// <summary>Radians, negative to look down.</summary>
    public double Pitch
    {
        get => _goal.Pitch;
        set => _goal.Pitch = Math.Clamp(Finite(value, nameof(value)), _minPitch, _maxPitch);
    }

    /// <summary>Metres from the eye to the focus. With <see cref="Orthographic"/> it stands for the size of the view.</summary>
    public double Distance
    {
        get => _goal.Distance;
        set => _goal.Distance = Math.Clamp(Finite(value, nameof(value)), _minDistance, _maxDistance);
    }

    /// <summary>
    /// Height of the ground at x and z in metres, or null where the land is not loaded: then the last height stays. With this function
    /// <see cref="Update"/> and <see cref="Snap"/> set the height of <see cref="Focus"/>. What is shown follows softly, so steps in the ground do
    /// not shake the view. It is called once per frame; keep one delegate instead of making one every frame.
    /// </summary>
    public Func<double, double, double?>? GroundHeight
    {
        get => _groundHeight;
        set
        {
            _groundHeight = value;
            _rise = 0;
            _grounded = false;
        }
    }

    /// <summary>
    /// Metres from the lower to the upper edge of the view, measured at the focus. The same as <see cref="Distance"/> in another unit, so a
    /// change of <see cref="Orthographic"/> keeps the size of the picture.
    /// </summary>
    public double OrthoHeight
    {
        get => HeightOf(_goal);
        set => Distance = Finite(value, nameof(value)) / HeightPerMetre;
    }

    /// <summary>Parallel view lines: things far away are as large as near ones.</summary>
    public bool Orthographic { get; set; }

    /// <summary>Vertical field of view in radians, 0.1 to 2.5.</summary>
    public double FovYRadians
    {
        get => _fovY;
        set => _fovY = Math.Clamp(Finite(value, nameof(value)), 0.1, 2.5);
    }

    /// <summary>
    /// Seconds after which about two thirds of a change are shown, 0 to 10; 0 shows it at once. A drag and a pinch always follow the hand
    /// without a delay.
    /// </summary>
    public double Smoothing
    {
        get => _smoothing;
        set => _smoothing = Math.Clamp(Finite(value, nameof(value)), 0, 10);
    }

    /// <summary>Limits in radians within a quarter turn. At first straight down to 10 degrees below the horizon.</summary>
    public void LimitPitch(double min, double max)
    {
        CheckLimits(min, max, -Math.PI / 2, Math.PI / 2);
        (_minPitch, _maxPitch) = (min, max);
        ApplyLimits();
    }

    /// <summary>Limits in metres, above 0 and up to 100,000. At first 4 to 200.</summary>
    public void LimitDistance(double min, double max)
    {
        CheckLimits(min, max, 0.001, 100_000);
        (_minDistance, _maxDistance) = (min, max);
        ApplyLimits();
    }

    /// <summary>The box that the focus stays in. At first there is none; infinite sides are allowed.</summary>
    public void LimitFocus(Double3 min, Double3 max)
    {
        if (!(min.X <= max.X && min.Y <= max.Y && min.Z <= max.Z))
        {
            throw new ArgumentException("The lower corner must not be above the upper one.", nameof(max));
        }

        (_minFocus, _maxFocus) = (min, max);
        ApplyLimits();
    }

    /// <summary>
    /// Applies <see cref="InputMap.PanX"/>, <see cref="InputMap.Pinch"/>, <see cref="InputMap.Turn"/> and the others of this frame. The ground
    /// at the height of the focus stays under the pointer. Call it once in <see cref="GameApp.OnFrame"/>, before <see cref="Update"/>.
    /// </summary>
    public void Control(InputMap input, int width, int height)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (width <= 0 || height <= 0)
        {
            return;
        }

        PointerState pointer = input.Pointer;
        if (input.PanX != 0 || input.PanY != 0)
        {
            Pan(pointer.X, pointer.Y, input.PanX, input.PanY, width, height);
        }

        bool fingers = input.Touch.Available;
        if (input.Pinch != 0)
        {
            Zoom(input.Pinch, pointer.X, pointer.Y, width, height, fingers);
        }

        if (input.Turn != 0 || input.Tilt != 0)
        {
            Start();
            Double3 centre = GroundOrFocus(pointer.X, pointer.Y, width, height);
            Swing(ref _shown, fingers ? centre : _shown.Focus, input);
            Swing(ref _goal, fingers ? centre : _goal.Focus, input);
        }
    }

    /// <summary>
    /// Zooms by <paramref name="doublings"/>, positive to come closer, with the ground under the pixel as the fixed point. For keys and buttons;
    /// the wheel and the fingers come through <see cref="Control"/>.
    /// </summary>
    public void Zoom(double doublings, double px, double py, int width, int height)
    {
        Finite(doublings, nameof(doublings));
        Finite(px + py, nameof(px));
        if (width > 0 && height > 0)
        {
            Zoom(doublings, px, py, width, height, atOnce: false);
        }
    }

    /// <summary>Moves the focus level by metres to the right and ahead as seen on the screen, for keys and the edges of the screen.</summary>
    public void Move(double right, double ahead)
    {
        (double sin, double cos) = Math.SinCos(Shown.Yaw);
        Focus += new Double3((sin * ahead) - (cos * right), 0, (cos * ahead) + (sin * right));
    }

    /// <summary>Brings what is shown closer to the goal. <paramref name="dt"/> in seconds.</summary>
    public void Update(double dt)
    {
        if (!_started)
        {
            Snap();
            return;
        }

        bool known = StandOnGround();
        if (!(dt > 0) && _smoothing > 0)
        {
            return;
        }

        double height = _groundHeight is null ? 0 : HeightAfter(dt > 0 ? dt : 0, known);
        if (_smoothing == 0)
        {
            _shown = _goal;
            _glide = default;
            SetHeight(height);
            DropFullTurns();
            return;
        }

        // The focus and the distance move by the same part, which keeps the fixed point of a zoom in its place on the way.
        double part = 1 - Math.Exp(-dt / _smoothing);
        _shown.Focus = Double3.Lerp(_shown.Focus, _goal.Focus, part);
        SetHeight(height);
        _glide = _glide * (1 - part);
        _shown.Yaw += (_goal.Yaw - _shown.Yaw) * part;
        _shown.Pitch += (_goal.Pitch - _shown.Pitch) * part;
        _shown.Distance += (_goal.Distance - _shown.Distance) * part;
        DropFullTurns();
    }

    /// <summary>Shows the goal at once, for example after the focus was set to a far place.</summary>
    public void Snap()
    {
        _grounded = StandOnGround();
        _rise = 0;
        _shown = _goal;
        _glide = default;
        _started = true;
        DropFullTurns();
    }

    /// <summary>
    /// The view that is shown now, for a window of this size in pixels. The clip planes suit land up to 512 m behind the focus; for more
    /// write <c>with { Far = ... }</c>. <see cref="PointerState.Ray"/> gives the line under the pointer.
    /// </summary>
    public Camera ToCamera(int width, int height)
    {
        View view = Shown;
        double distance = EyeDistance(view);
        return new Camera(view.Focus - (Forward(view) * distance), view.Yaw, view.Pitch, _fovY, width, height)
        {
            OrthoHeight = Orthographic ? HeightOf(view) : 0,
            FocusDistance = distance,

            // A near plane that grows with the distance keeps small steps in the ground from flickering when seen from far away.
            Near = Math.Max(distance / 100, CameraMatrices.Near),
            Far = distance + Math.Max(distance, CameraMatrices.Far),
        };
    }

    private double HeightPerMetre => 2 * Math.Tan(_fovY / 2);

    private View Shown => _started ? _shown : _goal;

    private double HeightOf(in View view) => view.Distance * HeightPerMetre;

    /// <summary>
    /// In a parallel view the eye may be anywhere on the line, so it goes back far enough for the ground at the lower edge and for hills.
    /// </summary>
    private double EyeDistance(in View view) => !Orthographic ? view.Distance
        : OrthoRelief + (HeightOf(view) / 2 / Math.Max(Math.Abs(Math.Tan(view.Pitch)), 0.1));

    private static Double3 Forward(in View view)
    {
        (double sinYaw, double cosYaw) = Math.SinCos(view.Yaw);
        (double sinPitch, double cosPitch) = Math.SinCos(view.Pitch);
        return new Double3(sinYaw * cosPitch, sinPitch, cosYaw * cosPitch);
    }

    /// <summary>Where the line through a pixel of the shown view meets the plane of the focus. False near and above the horizon.</summary>
    private bool TryGetGround(double px, double py, int width, int height, out Double3 point)
    {
        ToCamera(width, height).ScreenRay(px, py, out Double3 origin, out Double3 direction);
        View view = Shown;
        double along = (view.Focus.Y - origin.Y) / direction.Y;
        point = origin + (direction * along);
        point = new Double3(point.X, view.Focus.Y, point.Z);
        return along > 0 && (point - view.Focus).LengthSquared <= Reach * Reach * view.Distance * view.Distance;
    }

    private Double3 GroundOrFocus(double px, double py, int width, int height) =>
        TryGetGround(px, py, width, height, out Double3 point) ? point : Shown.Focus;

    private void Pan(double px, double py, double dx, double dy, int width, int height)
    {
        View view = Shown;
        Double3 step;
        if (TryGetGround(px - dx, py - dy, width, height, out Double3 from) && TryGetGround(px, py, width, height, out Double3 to))
        {
            step = from - to;
        }
        else
        {
            // Near the horizon the ground moves as if the pointer were in the middle of the view.
            double scale = HeightOf(view) / height, ahead = dy * scale / Math.Max(Math.Abs(Math.Sin(view.Pitch)), 0.2);
            (double sin, double cos) = Math.SinCos(view.Yaw);
            step = new Double3((cos * dx * scale) + (sin * ahead), 0, (cos * ahead) - (sin * dx * scale));
        }

        // A zoom that is still going on goes on.
        Start();
        _shown.Focus = ClampFocus(_shown.Focus + step);
        _goal.Focus = ClampFocus(_goal.Focus + step);
    }

    private void Swing(ref View view, Double3 centre, InputMap input)
    {
        (double sin, double cos) = Math.SinCos(input.Turn);
        Double3 arm = view.Focus - centre;
        view.Focus = ClampFocus(centre + new Double3((arm.X * cos) + (arm.Z * sin), arm.Y, (arm.Z * cos) - (arm.X * sin)));
        view.Yaw += input.Turn;
        view.Pitch = Math.Clamp(view.Pitch - input.Tilt, _minPitch, _maxPitch);
    }

    private void Zoom(double doublings, double px, double py, int width, int height, bool atOnce)
    {
        Start();
        Double3 centre = GroundOrFocus(px, py, width, height);
        double from = atOnce ? _shown.Distance : _goal.Distance;
        double distance = Math.Clamp(from * Math.Pow(2, -doublings), _minDistance, _maxDistance);
        Double3 focus = centre + ((_shown.Focus - centre) * (distance / _shown.Distance));
        _goal.Focus = ClampFocus(focus + _glide);
        _goal.Distance = distance;
        if (atOnce)
        {
            _shown.Focus = ClampFocus(focus);
            _shown.Distance = distance;
        }
    }

    /// <summary>Puts the goal on the ground. False if there is no function or its land is not loaded.</summary>
    private bool StandOnGround()
    {
        if (_groundHeight is null)
        {
            return false;
        }

        Double3 focus = _goal.Focus;
        double height = _groundHeight(focus.X, focus.Z) ?? double.NaN;
        bool known = double.IsFinite(height);
        _goal.Focus = ClampFocus(new Double3(focus.X, known ? height : focus.Y, focus.Z));
        return known;
    }

    /// <summary>
    /// The height of the shown focus after <paramref name="dt"/>: a critically damped spring, which neither starts with a jerk nor swings over.
    /// </summary>
    private double HeightAfter(double dt, bool known)
    {
        double goal = _goal.Focus.Y;
        if (!_grounded)
        {
            _grounded = known;
            _rise = 0;
            return known ? goal : _shown.Focus.Y;
        }

        const double Rate = 1 / GroundSmoothing;
        double off = _shown.Focus.Y - goal, slope = _rise + (Rate * off), fade = Math.Exp(-Rate * dt);
        _rise = (_rise - (Rate * slope * dt)) * fade;
        return goal + ((off + (slope * dt)) * fade);
    }

    private void SetHeight(double height)
    {
        if (_groundHeight is not null)
        {
            _shown.Focus = ClampFocus(new Double3(_shown.Focus.X, height, _shown.Focus.Z));
        }
    }

    private void Start()
    {
        if (!_started)
        {
            Snap();
        }
    }

    private void DropFullTurns()
    {
        double turns = Math.Round(_shown.Yaw / Math.Tau) * Math.Tau;
        _shown.Yaw -= turns;
        _goal.Yaw -= turns;
    }

    private void ApplyLimits()
    {
        Limit(ref _goal);
        Limit(ref _shown);
    }

    private void Limit(ref View view)
    {
        view.Focus = ClampFocus(view.Focus);
        view.Pitch = Math.Clamp(view.Pitch, _minPitch, _maxPitch);
        view.Distance = Math.Clamp(view.Distance, _minDistance, _maxDistance);
    }

    private Double3 ClampFocus(Double3 focus) => Double3.Min(Double3.Max(focus, _minFocus), _maxFocus);

    private static void CheckLimits(double min, double max, double lowest, double highest)
    {
        if (!(min >= lowest && min <= max && max <= highest))
        {
            throw new ArgumentOutOfRangeException(nameof(min), $"{min} to {max} is no range within {lowest} to {highest}.");
        }
    }

    private static double Finite(double value, string name) =>
        double.IsFinite(value) ? value : throw new ArgumentOutOfRangeException(name, value, "The value must be finite.");
}
