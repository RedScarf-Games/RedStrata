using System;
using RedStrata.Core.Mathematics;

namespace RedStrata.Audio;

/// <summary>Distance attenuation and panning for positional sounds.</summary>
public static class AudioSpatial
{
    /// <summary>
    /// Computes volume (0..1) and pan (-1..1) for a source. Yaw 0 faces +Z: forward = (sin yaw, 0, cos yaw),
    /// screen-right = (-cos yaw, 0, sin yaw).
    /// </summary>
    public static void Attenuate(Double3 listener, double listenerYaw, Double3 source, double maxDistance, out float volume, out float pan)
    {
        double dx = source.X - listener.X;
        double dy = source.Y - listener.Y;
        double dz = source.Z - listener.Z;
        double dist = Math.Sqrt(dx * dx + dy * dy + dz * dz);
        if (maxDistance <= 0.0 || dist >= maxDistance)
        {
            volume = 0f;
            pan = 0f;
            return;
        }

        double t = 1.0 - dist / maxDistance;
        volume = (float)(t * t);

        double sin = Math.Sin(listenerYaw);
        double cos = Math.Cos(listenerYaw);
        double horizontal = Math.Sqrt(dx * dx + dz * dz);
        if (horizontal < 1e-6)
        {
            pan = 0f;
            return;
        }

        double rightDot = (-cos * dx + sin * dz) / horizontal;
        pan = (float)Math.Clamp(rightDot, -1.0, 1.0);
    }
}
