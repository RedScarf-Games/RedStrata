using System;
using System.Collections.Generic;
using RedStrata.Core.Determinism;
using RedStrata.Core.Mathematics;
using RedStrata.Physics.Character;

namespace RedStrata.Gameplay;

/// <summary>
/// A walking body with eyes: collision, gravity, jumping, step-up and swimming. It has no window and no input device, so a
/// server can run one per client. The same inputs give the same positions on every platform.
/// </summary>
public sealed class Player
{
    /// <summary>Largest speed along one axis. Bounds the distance one step has to sweep.</summary>
    internal const double TopSpeed = 200;

    private const double MaxPitch = 1.55;
    private const double MaxStepSeconds = 1;

    /// <summary>How fast a horizontal push turns back into the wanted walk, in m/s²: normally, and in the air while the
    /// body is faster than it wants to be.</summary>
    private const double GroundFriction = 30;
    private const double AirFriction = 4;

    /// <summary>Height above the feet where water still counts for climbing out of it.</summary>
    private const double WadeHeight = 0.1;

    private readonly GameWorld _world;
    private readonly PlayerSettings _settings;
    private readonly CharacterController _controller;
    private readonly List<Aabb> _scratch = new();
    private CharacterState _state;
    private Double3 _previous;
    private bool _pushed; // the Velocity setter changed the horizontal velocity, and walking has not taken over again
    private bool _blocked; // the last step ran into something sideways
    private double _yaw;
    private double _pitch;
    private double _lookSensitivity;

    /// <summary>Creates a player standing at <paramref name="feet"/> and loads the area around it.</summary>
    public Player(GameWorld world, Double3 feet, PlayerSettings? settings = null)
    {
        ArgumentNullException.ThrowIfNull(world);
        _world = world;
        _settings = settings ?? new PlayerSettings();
        _settings.Validate();
        _lookSensitivity = _settings.LookSensitivity;
        _controller = new CharacterController(new CharacterSettings
        {
            Width = _settings.Width,
            Height = _settings.Height,
            StepHeight = _settings.StepHeight,
            GroundSnap = _settings.StepHeight,
            Gravity = _settings.Gravity,
            JumpSpeed = _settings.JumpSpeed,
            WalkSpeed = _settings.MaxSpeed,
            FlySpeed = _settings.MaxSpeed,
            SwimSpeed = _settings.SwimSpeed,
        });
        Teleport(feet);
    }

    /// <summary>Bottom centre of the body.</summary>
    public Double3 Feet => _state.Position;

    /// <summary>Eye position after the last step.</summary>
    public Double3 Eye => EyeOf(_state.Position);

    /// <summary>The space the body fills.</summary>
    public Aabb Body => Aabb.FromFeet(_state.Position, _settings.Width, _settings.Height);

    /// <summary>View direction in radians around Y. 0 looks along +Z.</summary>
    public double Yaw
    {
        get => _yaw;
        set => _yaw = Finite(value);
    }

    /// <summary>View direction up or down in radians, limited to 1.55 each way.</summary>
    public double Pitch
    {
        get => _pitch;
        set => _pitch = Math.Clamp(Finite(value), -MaxPitch, MaxPitch);
    }

    /// <summary>Unit vector of the view direction.</summary>
    public Double3 LookDirection
    {
        get
        {
            Heading(_yaw, out double sin, out double cos);
            double level = DetMath.Cos(_pitch);
            return new Double3(sin * level, DetMath.Sin(_pitch), cos * level);
        }
    }

    /// <summary>
    /// Velocity in m/s. Add to it to push the player. A changed horizontal part turns back into the wanted walk, fast on the
    /// ground and slowly in the air, and moves the body by at most <see cref="PlayerSettings.MaxSpeed"/>. To launch the
    /// player upwards change only Y: a horizontal 0 stops the run.
    /// </summary>
    public Double3 Velocity
    {
        get => _state.Velocity;
        set
        {
            var v = new Double3(Limit(value.X), Limit(value.Y), Limit(value.Z));
            _pushed |= v.X != _state.Velocity.X || v.Z != _state.Velocity.Z;
            _state.Velocity = v;
            if (v.Y > 0) _state.OnGround = false; // otherwise the ground snap pulls the body back
        }
    }

    /// <summary>True when the body stands on something.</summary>
    public bool OnGround => _state.OnGround;

    /// <summary>True when the middle of the body is in a fluid.</summary>
    public bool InFluid => _state.InFluid;

    /// <summary>Walking, flying or noclip.</summary>
    public CharacterMode Mode
    {
        get => _state.Mode;
        set => _state.Mode = value;
    }

    /// <summary>Eye position between the last two steps: 0 is the previous step, 1 the last one.</summary>
    public Double3 EyeAt(double alpha) =>
        EyeOf(Double3.Lerp(_previous, _state.Position, double.IsNaN(alpha) ? 1 : Math.Clamp(alpha, 0, 1)));

    /// <summary>Radians of turn per mouse count. Starts from <see cref="PlayerSettings.LookSensitivity"/>.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative or not finite.</exception>
    public double LookSensitivity
    {
        get => _lookSensitivity;
        set
        {
            if (!(value >= 0) || !double.IsFinite(value)) throw new ArgumentOutOfRangeException(nameof(value), "The look sensitivity must be finite and 0 or above.");
            _lookSensitivity = value;
        }
    }

    /// <summary>Turns the view by mouse counts, for example <c>InputMap.LookX</c> and <c>LookY</c>.</summary>
    public void Look(double dx, double dy)
    {
        Yaw -= Finite(dx) * _lookSensitivity;
        Pitch -= Finite(dy) * _lookSensitivity;
    }

    /// <summary>
    /// Moves the body by one step. Holds still while a column under the body is not loaded. Uses the yaw of the input for
    /// the walk direction and leaves <see cref="Yaw"/> alone. Holding jump against a bank climbs out of a fluid.
    /// </summary>
    /// <param name="input">Wanted movement. Numbers that are not finite read as 0; axes are limited to -1..1.</param>
    /// <param name="speed">Speed at full input in m/s, limited to 0..<see cref="PlayerSettings.MaxSpeed"/>, and to
    /// <see cref="PlayerSettings.SwimSpeed"/> in a fluid.</param>
    /// <param name="dt">Seconds per step, 0 to 1.</param>
    public void Step(in MoveInput input, double speed, double dt)
    {
        if (!(dt >= 0 && dt <= MaxStepSeconds)) throw new ArgumentOutOfRangeException(nameof(dt), "A step lasts 0 to 1 second.");
        _previous = _state.Position;
        if (dt == 0 || !_world.Collision.IsLoaded(Body)) return;

        // The controller samples the fluid at the same point, so the scale below always fits the mode it picks.
        bool walks = _state.Mode == CharacterMode.Walking;
        bool swims = walks && InFluidAt(_settings.Height * 0.5);
        double modeSpeed = swims ? _settings.SwimSpeed : _settings.MaxSpeed;
        speed = double.IsNaN(speed) ? 0 : Math.Clamp(speed, 0, modeSpeed);
        Double3 wanted = Direction(in input, swims || !walks) * speed;

        // Swimming ends when the middle of the body leaves the fluid, too low to step onto the bank. Let it jump from there.
        if (walks && !swims && input.Jump && _blocked && InFluidAt(WadeHeight)) _state.OnGround = true;

        // The controller keeps and damps the velocity of a swimmer itself.
        Double3 velocity = wanted;
        if (swims) _pushed = false;
        else if (_pushed) velocity = Approach(wanted, dt);

        // A push changes evenly during the step, so the mean of both ends covers the same distance at any step rate.
        Double3 mean = _pushed ? new Double3((_state.Velocity.X + velocity.X) * 0.5, wanted.Y, (_state.Velocity.Z + velocity.Z) * 0.5) : wanted;
        Double3 move = modeSpeed > 0 ? mean / modeSpeed : default;
        _controller.Step(ref _state, new CharacterInput(move, input.Jump), dt, _world.Collision, _world.Hosted.Fluids, _scratch);

        Double3 v = _state.Velocity;
        bool hitX = mean.X != 0 && v.X == 0;
        bool hitZ = mean.Z != 0 && v.Z == 0;
        _blocked = hitX || hitZ;
        if (_pushed)
        {
            v = new Double3(hitX ? 0 : velocity.X, v.Y, hitZ ? 0 : velocity.Z);
            _pushed = velocity.X != wanted.X || velocity.Z != wanted.Z;
        }

        _state.Velocity = v.WithY(Limit(v.Y));
    }

    /// <summary>Horizontal velocity after one step of turning a push back into the wanted walk.</summary>
    private Double3 Approach(Double3 wanted, double dt)
    {
        var now = new Double3(_state.Velocity.X, 0, _state.Velocity.Z);
        Double3 change = wanted.WithY(0) - now;
        bool flung = _state.Mode == CharacterMode.Walking && !_state.OnGround && now.LengthSquared > wanted.LengthSquared;
        double limit = (flung ? AirFriction : GroundFriction) * dt;
        double length = change.Length;
        return length <= limit ? wanted : (now + change * (limit / length)).WithY(wanted.Y);
    }

    private bool InFluidAt(double height) => _world.Hosted.Fluids.Sample(_state.Position + new Double3(0, height, 0), out _);

    /// <summary>Puts the body somewhere else at rest, and loads the area there before returning.</summary>
    public void Teleport(Double3 feet)
    {
        GameWorld.RequirePosition(feet, nameof(feet));
        _world.LoadArea(feet);
        _state = new CharacterState(feet, _state.Mode);
        _previous = feet;
        _pushed = false;
        _blocked = false;
    }

    /// <summary>Wanted direction, at most 1 long, so that a diagonal is not faster and a half-pressed stick stays slow.</summary>
    private static Double3 Direction(in MoveInput input, bool climbs)
    {
        double ahead = Math.Clamp(Finite(input.Ahead), -1, 1);
        double side = Math.Clamp(Finite(input.Side), -1, 1);
        Heading(Finite(input.Yaw), out double sin, out double cos);
        double up = climbs ? (input.Jump ? 1 : 0) - (input.Down ? 1 : 0) : 0;
        var direction = new Double3(sin * ahead - cos * side, up, cos * ahead + sin * side);
        double length = direction.Length;
        return length > 1 ? direction / length : direction;
    }

    private static void Heading(double yaw, out double sin, out double cos)
    {
        yaw %= DetMath.TwoPi; // exact; DetMath loses its range reduction on huge angles
        sin = DetMath.Sin(yaw);
        cos = DetMath.Cos(yaw);
    }

    private Double3 EyeOf(Double3 feet) => feet + new Double3(0, _settings.EyeHeight, 0);

    private static double Finite(double value) => double.IsFinite(value) ? value : 0;

    private static double Limit(double value) => Math.Clamp(Finite(value), -TopSpeed, TopSpeed);
}
