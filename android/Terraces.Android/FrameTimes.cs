#if RS_MEASURE
using System;
using System.Globalization;

namespace Terraces.Android;

/// <summary>Times in milliseconds of one measured period, kept without allocation while it runs.</summary>
internal sealed class FrameTimes
{
    private readonly double[] _values = new double[65536];
    private int _count;

    public int Count => _count;

    public void Clear() => _count = 0;

    public void Add(double milliseconds)
    {
        if (_count < _values.Length)
        {
            _values[_count++] = milliseconds;
        }
    }

    /// <summary>"frames=.. avg=.. p95=.. p99=.. worst=.. ms". Sorts the values.</summary>
    public string Summary()
    {
        if (_count == 0)
        {
            return "frames=0";
        }

        Array.Sort(_values, 0, _count);
        double sum = 0;
        for (int i = 0; i < _count; i++)
        {
            sum += _values[i];
        }

        return string.Create(CultureInfo.InvariantCulture,
            $"frames={_count} avg={sum / _count:F2} p95={At(95):F2} p99={At(99):F2} worst={_values[_count - 1]:F2} ms");
    }

    /// <summary>Memory of the process now: all of it, the managed heap and the native heap.</summary>
    public static string Memory() => string.Create(CultureInfo.InvariantCulture,
        $"memory pss={(global::Android.OS.Debug.Pss / 1024)} MB managed={GC.GetTotalMemory(false) >> 20} MB native={(global::Android.OS.Debug.NativeHeapAllocatedSize >> 20)} MB");

    private double At(int percent) => _values[Math.Min(_count - 1, _count * percent / 100)];
}
#endif
