using System;
using RedStrata.Core.Mathematics;
using RedStrata.Core.Serialization;
using RedStrata.Entities;
using RedStrata.Replication.Session;

namespace RedStrata.Client;

/// <summary>The part of <see cref="PredictedBody{TState, TInput}"/> that <see cref="RemoteWorld"/> calls.</summary>
internal interface IPredicted
{
    void Advance(double seconds);

    void Reconcile();
}

/// <summary>
/// Moves the own player at once and not one round trip later. Each step is sent to the server as an input and made here too. A
/// snapshot brings the state of the server after a certain input; the later ones are applied to it again, and when the result
/// differs, the shown place glides to the new one.
/// </summary>
public sealed class PredictedBody<TState, TInput> : IPredicted
    where TState : struct
    where TInput : struct
{
    /// <summary>A correction is gone after this time.</summary>
    public const double FadeSeconds = 0.1;

    /// <summary>A longer correction is a teleport and shown at once.</summary>
    public const double SnapDistance = 2;

    /// <summary>
    /// A step that goes farther ends the connection. The speed comes from the server, and with an absurd one the steps that are
    /// made again after each snapshot would take for ever.
    /// </summary>
    public const double MaxStepDistance = 100;

    /// <summary>
    /// The prediction runs ahead of the server by at most this time, which is more than any playable connection needs. After that
    /// the body waits, because nothing that it does would be sure.
    /// </summary>
    public const double MaxAheadSeconds = 2;

    private readonly RemoteWorld _world;
    private readonly IPrediction<TState, TInput> _model;
    private readonly ByteWriter _writer = new(SessionMessages.MaxInputBytes);
    private readonly ulong[] _numbers;
    private readonly TInput[] _inputs;
    private TState _state;
    private Double3 _before; // position before the last step
    private Double3 _offset;
    private double _fadeSpeed;

    /// <summary>Creates the body of the own player. A world has one; create it once the world is not Connecting any more.</summary>
    public PredictedBody(RemoteWorld world, IPrediction<TState, TInput> model)
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(model);
        _world = world;
        _model = model;
        int ahead = Math.Max(8, (int)Math.Ceiling(MaxAheadSeconds * world.TickRate));
        _numbers = new ulong[ahead];
        _inputs = new TInput[ahead];
        world.SetPredicted(this);
        ((IPredicted)this).Reconcile();
    }

    /// <summary>True once the server sent the state of the player.</summary>
    public bool IsReady { get; private set; }

    /// <summary>The predicted state after the newest step. The rules of the game use this, not <see cref="DrawPosition"/>.</summary>
    public ref readonly TState State => ref _state;

    /// <summary>What is left of the last corrections. Zero most of the time.</summary>
    public Double3 DrawOffset => _offset;

    /// <summary>Where to draw the player: between the last two steps, and with <see cref="DrawOffset"/>. For the camera too.</summary>
    public Double3 DrawPosition => Double3.Lerp(_before, _model.PositionOf(in _state), _world.StepFraction) + _offset;

    /// <summary>Metres between the prediction and what the last snapshot made of it.</summary>
    public double LastCorrection { get; private set; }

    /// <summary>Makes one step: sends the input and moves. Call it as often as <see cref="RemoteWorld.StepsDue"/> says.</summary>
    /// <returns>False when nothing was sent, because the world is not <see cref="RemoteState.Playing"/>.</returns>
    /// <exception cref="ArgumentException">The input takes no or more than 64 bytes.</exception>
    public bool Step(in TInput input)
    {
        if (!IsReady || _world.State != RemoteState.Playing) return false;
        _writer.Reset();
        _model.Write(in input, _writer);
        ulong number = _world.SendInput(_writer.WrittenSpan);
        if (number == 0) return false;

        var reader = new ByteReader(_writer.WrittenSpan);
        int slot = (int)(number % (ulong)_numbers.Length);
        _numbers[slot] = number;
        _inputs[slot] = _model.Read(ref reader);
        _before = _model.PositionOf(in _state);
        ulong used = _world.LastInputUsed;
        if (number > used && number - used > (ulong)_numbers.Length) return true; // the server is silent, see MaxAheadSeconds
        _model.Step(ref _state, in _inputs[slot], _world.SecondsPerTick);
        return true;
    }

    void IPredicted.Advance(double seconds)
    {
        double length = _offset.Length;
        double left = length - (_fadeSpeed * seconds);
        _offset = left > 0 ? _offset * (left / length) : Double3.Zero;
    }

    void IPredicted.Reconcile()
    {
        if (!_world.TryGetSelf(out Entity self)) return;
        TState state;
        Double3 before;
        try
        {
            if (!_model.TryRead(_world.Entities, self, out state)) return;
            if (!TryRepeat(ref state, out before))
            {
                _world.Fail("the player is outside the world or absurdly fast");
                return;
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) // what the rules throw at bad values, such as an infinite speed
        {
            _world.Fail("state of the player: " + ex.Message);
            return;
        }

        if (_world.State == RemoteState.Closed) return;
        Double3 old = _model.PositionOf(in _state);
        Double3 change = old - _model.PositionOf(in state);
        _state = state;
        if (!IsReady)
        {
            IsReady = true;
            _before = before;
            return;
        }

        LastCorrection = change.Length;
        if (LastCorrection == 0) return;
        _before = before;
        _offset += change;
        double left = _offset.Length;
        if (LastCorrection > SnapDistance || left > SnapDistance)
        {
            _offset = Double3.Zero;
            return;
        }

        // Many small corrections in a row must not keep restarting the fade of a large one.
        _fadeSpeed = Math.Max(left / FadeSeconds, _offset == change ? 0 : _fadeSpeed);
    }

    /// <summary>Makes the steps again that the server had not made. <paramref name="before"/> is the position before the last one.</summary>
    private bool TryRepeat(ref TState state, out Double3 before)
    {
        before = _model.PositionOf(in state);
        if (!RemoteWorld.IsValid(before)) return false;
        ulong sent = _world.LastInputSent;
        ulong next = _world.LastInputUsed + 1;
        if (sent >= (ulong)_numbers.Length) next = Math.Max(next, sent - (ulong)_numbers.Length + 1);
        Double3 position = before;
        for (; next <= sent; next++)
        {
            int slot = (int)(next % (ulong)_numbers.Length);
            if (_numbers[slot] != next) continue; // left out after a pause: no step was made
            before = position;
            _model.Step(ref state, in _inputs[slot], _world.SecondsPerTick);
            position = _model.PositionOf(in state);
            if (!RemoteWorld.IsValid(position) || (position - before).LengthSquared > MaxStepDistance * MaxStepDistance) return false;
        }

        return true;
    }
}
