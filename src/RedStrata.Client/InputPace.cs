using System;

namespace RedStrata.Client;

/// <summary>
/// Keeps the inputs of the client a little ahead of the server. The clocks of two machines never run equally fast, so the client
/// makes its steps slightly faster or slower, by what each snapshot tells of the inputs that wait on the server. No input is
/// dropped for that. Only after a jump, such as a longer way through the network, numbers are skipped.
/// </summary>
internal sealed class InputPace(int tickRate)
{
    /// <summary>Largest change of the pace. Not visible, and 20 times the error of a bad clock.</summary>
    public const double MaxChange = 0.02;

    /// <summary>
    /// The fewest inputs that waited in the last seconds should be in this range: with one left, two lost packets in a row do no
    /// harm, and with more than two the server only uses the inputs later than it could.
    /// </summary>
    private const double AimLow = 1, AimHigh = 2;

    /// <summary>Change of the pace for each input that is missing or too many.</summary>
    private const double Gain = 0.01;

    /// <summary>The fewest are looked for in this time, in parts: long enough to see the jitter and the loss of the link.</summary>
    private const double PartSeconds = 0.5;
    private const int Parts = 8;

    /// <summary>Inputs that come too late for this long will do so from now on. A lost burst is over sooner.</summary>
    private const double LateSeconds = 0.25;

    private readonly double[] _fewest = new double[Parts];
    private int _part;
    private int _partsUsed;
    private double _partTime;
    private double _extra; // steps made by a changed pace
    private double _lateFor = -1;
    private int _lateBy;
    private ulong _ignoreBelow;

    /// <summary>Factor for the pace of the steps.</summary>
    public double Pace { get; private set; } = 1;

    /// <summary>The fewest inputs that waited lately, as far as known.</summary>
    public double? Fewest { get; private set; }

    public void Advance(double seconds)
    {
        _extra += (Pace - 1) * seconds * tickRate;
        if (_lateFor >= 0) _lateFor += seconds;
        _partTime += seconds;
        if (_partTime < PartSeconds) return;
        _partTime = 0;
        _part = (_part + 1) % Parts;
        _fewest[_part] = double.PositiveInfinity;
        _partsUsed = Math.Min(_partsUsed + 1, Parts);
    }

    /// <summary>Takes what a snapshot tells. Returns how many numbers must be skipped, usually 0.</summary>
    /// <param name="lastInput">Last number that the server used.</param>
    /// <param name="waiting">Inputs that wait after it, null while the server uses none.</param>
    /// <param name="sent">Last number that the client gave.</param>
    public int Observe(ulong lastInput, int? waiting, ulong sent)
    {
        if (waiting is not { } count)
        {
            Reset();
            return lastInput > sent ? Skipped((int)(lastInput - sent), sent) : 0;
        }

        if ((long)lastInput + count < (long)_ignoreBelow) return 0; // from before the last skip

        if (count >= 0)
        {
            _lateFor = -1;
        }
        else if (_lateFor < 0)
        {
            _lateFor = 0;
            _lateBy = -count;
        }
        else
        {
            _lateBy = Math.Min(_lateBy, -count);
            if (_lateFor >= LateSeconds)
            {
                Reset();
                return Skipped(_lateBy + (int)AimHigh, sent);
            }
        }

        // Kept without the own changes since, so that older parts stay comparable while the pace changes.
        if (_partsUsed == 0)
        {
            Array.Fill(_fewest, double.PositiveInfinity);
            _partsUsed = 1;
        }

        _fewest[_part] = Math.Min(_fewest[_part], count - _extra);
        double fewest = double.PositiveInfinity;
        foreach (double f in _fewest) fewest = Math.Min(fewest, f);
        fewest += _extra;
        Fewest = fewest;
        double off = fewest < AimLow ? AimLow - fewest : fewest > AimHigh ? AimHigh - fewest : 0;
        Pace = 1 + Math.Clamp(off * Gain, -MaxChange, MaxChange);
        return 0;
    }

    private int Skipped(int count, ulong sent)
    {
        _ignoreBelow = sent + (ulong)count + 1;
        return count;
    }

    private void Reset()
    {
        _partsUsed = 0;
        _lateFor = -1;
        Pace = 1;
        Fewest = null;
    }
}
