using System;

namespace RedStrata.Replication;

/// <summary>Tuning for <see cref="EntityReplicator"/>.</summary>
public sealed class ReplicationOptions
{
    /// <summary>Maximum distance in metres at which an entity is of interest to a client.</summary>
    public double InterestRadius { get; init; } = 128.0;

    /// <summary>Maximum number of interesting entities per client, nearest first, 1 to <see cref="MaxNearestK"/>.</summary>
    public int NearestK { get; init; } = 32;

    /// <summary>Largest <see cref="NearestK"/>.</summary>
    public const int MaxNearestK = 256;

    /// <summary>Maximum packet size in bytes produced by one build.</summary>
    public int ByteBudget { get; init; } = 1200;

    /// <summary>Throws when a value is out of range.</summary>
    public void Validate()
    {
        if (!(InterestRadius > 0.0) || double.IsInfinity(InterestRadius))
        {
            throw new ArgumentOutOfRangeException(nameof(InterestRadius), "Interest radius must be finite and positive.");
        }

        if (NearestK < 1 || NearestK > MaxNearestK)
        {
            throw new ArgumentOutOfRangeException(nameof(NearestK), "NearestK must be in 1..256.");
        }

        if (ByteBudget < 256 || ByteBudget > 65536)
        {
            throw new ArgumentOutOfRangeException(nameof(ByteBudget), "ByteBudget must be in 256..65536.");
        }
    }
}
