using System;
using System.Buffers.Binary;

namespace RedStrata.Replication.Session;

/// <summary>
/// The inputs of one player on the server. The client sends one numbered input for each of its steps, and each packet repeats the
/// ones before it, so a lost packet costs nothing. <see cref="TryTake"/> gives exactly one input for each tick, so a client that
/// sends more, or skips numbers, moves no faster.
/// </summary>
/// <remarks>
/// A number stands for one step on both sides. When the input of a tick is missing, the last one is repeated and uses the number up;
/// the real one is dropped if it still comes. So the two sides stay in step, and an input that did not change is repeated without an
/// error. After <see cref="RepeatLimit"/> ticks without a real input the player stands: no more numbers are used, and the queue
/// starts again with the newest inputs. Numbers only grow; a client that made no steps for a while skips numbers, see
/// <see cref="ClientSession.SkipInputs"/>. All memory is taken once, and nothing here throws on bad input.
/// </remarks>
public sealed class InputQueue
{
    /// <summary>For how long the last input is repeated: longer than a usual gap in the arrivals, too short to walk far without a player.</summary>
    public const double RepeatSeconds = 1.0 / 6;

    /// <summary>How much may wait before the queue is cut. Only the last limit, for example after the server stood still.</summary>
    public const double MaxWaitSeconds = 0.25;

    /// <summary>Inputs that wait when the queue starts: one for the next tick and one for a packet that is late or lost.</summary>
    public const int StartWaiting = 2;

    /// <summary>Numbers further ahead of the newest one are refused. More than a client can skip before its connection times out.</summary>
    public const int MaxAhead = 1 << 16;

    /// <summary>A power of two, above the <see cref="MaxWaitSeconds"/> of the highest tick rate, 240.</summary>
    private const int Slots = 64;

    private const int HeaderBytes = 10;

    private readonly byte[] _bytes = new byte[Slots * SessionMessages.MaxInputBytes];
    private readonly ulong[] _numbers = new ulong[Slots]; // 0: never used, numbers start at 1
    private readonly byte[] _lengths = new byte[Slots];
    private readonly byte[] _last = new byte[SessionMessages.MaxInputBytes];
    private readonly int _maxWaiting;
    private int _lastLength;
    private int _repeats;
    private int _startTicks;
    private ulong _newest;

    /// <summary>Creates an empty queue for a server with the given ticks per second.</summary>
    public InputQueue(int tickRate)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(tickRate);
        RepeatLimit = RepeatLimitFor(tickRate);
        _maxWaiting = Math.Clamp((int)Math.Ceiling(Math.Min(tickRate, 100_000) * MaxWaitSeconds) + StartWaiting, StartWaiting + 1, Slots);
    }

    /// <summary>Ticks in a row for which <see cref="TryTake"/> repeats the last input.</summary>
    public int RepeatLimit { get; }

    /// <summary>Number of the last input that was used or repeated, 0 before the first.</summary>
    public ulong LastUsed { get; private set; }

    /// <summary>True while no input is used: before the first one and after a longer pause.</summary>
    public bool IsStanding { get; private set; } = true;

    /// <summary>
    /// How far the newest input that arrived is ahead of the last used one; null while <see cref="IsStanding"/>. Below 0 the server
    /// repeats inputs that did not arrive. The client sets its pace by this.
    /// </summary>
    public int? Waiting => IsStanding ? null : (int)Math.Clamp((long)(_newest - LastUsed), -SessionMessages.MaxInputsWaiting, SessionMessages.MaxInputsWaiting);

    /// <summary>Packets that were malformed or numbered too far ahead.</summary>
    public long Refused { get; private set; }

    /// <summary>Ticks on which the last input was repeated.</summary>
    public long Repeated { get; private set; }

    /// <summary>The <see cref="RepeatLimit"/> at a tick rate. The client needs it too, to skip numbers that the server used up.</summary>
    public static int RepeatLimitFor(int tickRate) => Math.Max(3, (int)Math.Min(1000, Math.Ceiling(tickRate * RepeatSeconds)));

    /// <summary>Takes one packet of <see cref="SessionMessages.TypeInput"/>. Returns false, and changes nothing, when it is refused.</summary>
    public bool Receive(ReadOnlySpan<byte> packet)
    {
        if (!TryReadHeader(packet, out ulong newest, out int count) || (newest > Highest && newest - Highest > MaxAhead))
        {
            Refused++;
            return false;
        }

        int at = HeaderBytes;
        for (ulong n = newest - (ulong)count + 1; ; n++)
        {
            int length = packet[at];
            Store(n, packet.Slice(at + 1, length));
            at += 1 + length;
            if (n == newest) break;
        }

        if (newest > _newest) _newest = newest;
        return true;
    }

    /// <summary>
    /// The input for this tick; call once per tick. False when the player stands. The bytes are valid until the next call.
    /// </summary>
    public bool TryTake(out ReadOnlySpan<byte> input)
    {
        input = default;
        if (IsStanding && !TryStart()) return false;
        if (_newest > LastUsed && _newest - LastUsed > (ulong)_maxWaiting) LastUsed = _newest - StartWaiting;

        ulong next = LastUsed + 1;
        int slot = (int)(next % Slots);
        if (_numbers[slot] == next)
        {
            _lastLength = _lengths[slot];
            _bytes.AsSpan(slot * SessionMessages.MaxInputBytes, _lastLength).CopyTo(_last);
            _repeats = 0;
        }
        else if (_repeats == RepeatLimit)
        {
            IsStanding = true;
            _startTicks = 0;
            return false;
        }
        else
        {
            _repeats++;
            Repeated++;
        }

        LastUsed = next;
        input = _last.AsSpan(0, _lastLength);
        return true;
    }

    private ulong Highest => Math.Max(_newest, LastUsed);

    /// <summary>Starts with the newest inputs, once enough of them wait. A single one does not wait for ever.</summary>
    private bool TryStart()
    {
        if (_newest <= LastUsed) return false;
        ulong first = _newest - Math.Min(_newest - LastUsed, StartWaiting) + 1;
        while (first < _newest && _numbers[(int)(first % Slots)] != first) first++;
        if (_newest - first + 1 < StartWaiting && ++_startTicks < StartWaiting) return false;
        LastUsed = first - 1;
        IsStanding = false;
        _repeats = 0;
        return true;
    }

    /// <summary>Keeps an input. One that was used, or that is there already, stays as it is.</summary>
    private void Store(ulong number, ReadOnlySpan<byte> input)
    {
        int slot = (int)(number % Slots);
        if (number <= LastUsed || number <= _numbers[slot]) return;
        _numbers[slot] = number;
        _lengths[slot] = (byte)input.Length;
        input.CopyTo(_bytes.AsSpan(slot * SessionMessages.MaxInputBytes));
    }

    /// <summary>Checks the whole packet, so that nothing of a broken one is used.</summary>
    private static bool TryReadHeader(ReadOnlySpan<byte> packet, out ulong newest, out int count)
    {
        newest = 0;
        count = 0;
        if (packet.Length < HeaderBytes || packet[0] != SessionMessages.TypeInput) return false;
        newest = BinaryPrimitives.ReadUInt64LittleEndian(packet[1..]);
        count = packet[9];
        if (count is < 1 or > SessionMessages.MaxInputsPerPacket || newest < (ulong)count) return false;
        int at = HeaderBytes;
        for (int i = 0; i < count; i++)
        {
            if (at >= packet.Length || packet[at] is < 1 or > SessionMessages.MaxInputBytes) return false;
            at += 1 + packet[at];
        }

        return at == packet.Length;
    }
}
