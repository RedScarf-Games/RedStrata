using System;
using System.Collections.Generic;
using RedStrata.Core.Serialization;
using RedStrata.Testing;

namespace RedStrata.Replication.Tests;

/// <summary>
/// One server and one client on a simulated link. An acknowledgement arrives <see cref="AckDelay"/> ticks after its packet was
/// sent, unless either is lost. Reordering adds up to three ticks to a packet or acknowledgement.
/// </summary>
internal sealed class ReplLink
{
    private readonly List<(int Due, byte[] Bytes)> _packets = new();
    private readonly List<(int Due, long Id, uint Earlier)> _acks = new();
    private ulong _rng;
    private int _now;

    public ReplLink(ReplicationOptions options, ulong seed = 1)
    {
        Radius = options.InterestRadius;
        Server = new ReplServer(options);
        Client = new ReplClient(Server.Registry);
        _rng = seed;
    }

    public ReplServer Server { get; }

    public ReplClient Client { get; }

    public double Radius { get; }

    public int AckDelay { get; set; }

    public int LossPercent { get; set; }

    public bool Reorder { get; set; }

    public bool AcksStopped { get; set; }

    public int Sent { get; private set; }

    /// <summary>Numbers (from 0) of packets that are lost.</summary>
    public HashSet<int> Lost { get; } = new();

    public int LastLength { get; private set; }

    /// <summary>Called after each packet that the mirror applied.</summary>
    public Action? Applied { get; set; }

    public int Roll(int bound) => (int)(ReplRng.Next(ref _rng) % (ulong)bound);

    public void Tick()
    {
        Server.Replicator.Tick();
        using var writer = new ByteWriter(65536);
        Server.Replicator.Build(Client.View, writer);
        LastLength = writer.Length;
        bool lost = Lost.Contains(Sent++) || Roll(100) < LossPercent;
        if (!lost && writer.Length > 0) _packets.Add((_now + AckDelay / 2 + (Reorder ? Roll(4) : 0), writer.ToArray()));

        for (int i = 0; i < _packets.Count; i++)
        {
            if (_packets[i].Due > _now) continue;
            ReplicationApplyResult result = Client.Mirror.Apply(_packets[i].Bytes);
            _packets.RemoveAt(i--);
            if (result == ReplicationApplyResult.Applied) Applied?.Invoke();
            if (result != ReplicationApplyResult.Applied || AcksStopped || Roll(100) < LossPercent) continue;
            _acks.Add((_now + AckDelay - AckDelay / 2 + (Reorder ? Roll(4) : 0), Client.Mirror.LastApplied, Client.Mirror.AppliedBefore));
        }

        for (int i = 0; i < _acks.Count; i++)
        {
            if (_acks[i].Due > _now) continue;
            Client.View.Acknowledge(_acks[i].Id, _acks[i].Earlier);
            _acks.RemoveAt(i--);
        }

        _now++;
    }

    public void Run(int ticks)
    {
        for (int i = 0; i < ticks; i++) Tick();
    }

    /// <summary>Stops loss and reordering and lets the world rest.</summary>
    public void Settle()
    {
        LossPercent = 0;
        Reorder = false;
        AcksStopped = false;
        Lost.Clear();
        Run(150 + 3 * AckDelay);
        Assert.True(LastLength <= 16, LastLength + " bytes for a snapshot without a change");
    }
}
