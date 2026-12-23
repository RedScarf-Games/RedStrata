using System;
using System.Collections.Generic;
using System.Diagnostics;
using RedStrata.Core.Mathematics;
using RedStrata.Testing;
using RedStrata.World.Networks;

namespace RedStrata.World.Tests;

public sealed class NetworkGraphTests
{
    private const byte PosX = 1;
    private const byte NegX = 2;
    private const byte AllSides = 0x3F;
    private const byte Line = PosX | NegX;

    private static void AddLine(NetworkGraph graph, int from, int to, long capacity = 1)
    {
        for (int x = from; x <= to; x++)
        {
            Assert.True(graph.AddNode(new Int3(x, 0, 0), 0, capacity, Line));
        }
    }

    [Test]
    public void NetworkGraphMergesOnBridgingAdd()
    {
        var graph = new NetworkGraph();
        Assert.True(graph.AddNode(new Int3(0, 0, 0), 0, 1, PosX));
        Assert.True(graph.AddNode(new Int3(2, 0, 0), 0, 1, NegX));
        Assert.Equal(2, graph.NetworkCount);

        Assert.True(graph.AddNode(new Int3(1, 0, 0), 0, 1, Line));
        Assert.Equal(1, graph.NetworkCount);
        Assert.Equal(graph.NetworkOf(new Int3(0, 0, 0)), graph.NetworkOf(new Int3(2, 0, 0)));
    }

    [Test]
    public void NetworkGraphSplitsOnCutIntoTwoParts()
    {
        var graph = new NetworkGraph();
        AddLine(graph, 0, 6);
        Assert.Equal(1, graph.NetworkCount);

        Assert.True(graph.RemoveNode(new Int3(3, 0, 0)));
        Assert.Equal(2, graph.NetworkCount);
        Assert.NotEqual(graph.NetworkOf(new Int3(2, 0, 0)), graph.NetworkOf(new Int3(4, 0, 0)));
    }

    [Test]
    public void NetworkGraphSplitsOnCutIntoThreeParts()
    {
        var graph = new NetworkGraph();
        AddLine(graph, 0, 6);

        Assert.True(graph.RemoveNode(new Int3(2, 0, 0)));
        Assert.True(graph.RemoveNode(new Int3(4, 0, 0)));
        Assert.Equal(3, graph.NetworkCount);
        Assert.Equal(graph.NetworkOf(new Int3(0, 0, 0)), graph.NetworkOf(new Int3(1, 0, 0)));
        Assert.Equal(graph.NetworkOf(new Int3(5, 0, 0)), graph.NetworkOf(new Int3(6, 0, 0)));
        Assert.NotEqual(graph.NetworkOf(new Int3(0, 0, 0)), graph.NetworkOf(new Int3(5, 0, 0)));
    }

    [Test]
    public void NetworkGraphSideMasksBlockConnection()
    {
        var graph = new NetworkGraph();
        Assert.True(graph.AddNode(new Int3(0, 0, 0), 0, 1, AllSides));
        Assert.True(graph.AddNode(new Int3(1, 0, 0), 0, 1, AllSides & ~NegX));
        Assert.Equal(2, graph.NetworkCount);

        Assert.True(graph.RemoveNode(new Int3(1, 0, 0)));
        Assert.True(graph.AddNode(new Int3(1, 0, 0), 0, 1, AllSides));
        Assert.Equal(1, graph.NetworkCount);
    }

    [Test]
    public void NetworkGraphIdsStayStableAcrossUnrelatedEdits()
    {
        var graph = new NetworkGraph();
        AddLine(graph, 5, 7);
        long id = graph.NetworkOf(new Int3(5, 0, 0));

        Assert.True(graph.AddNode(new Int3(100, 100, 100), 0, 1, AllSides));
        Assert.Equal(id, graph.NetworkOf(new Int3(5, 0, 0)));
        Assert.True(graph.RemoveNode(new Int3(100, 100, 100)));
        Assert.Equal(id, graph.NetworkOf(new Int3(5, 0, 0)));
        Assert.Equal(id, graph.NetworkOf(new Int3(7, 0, 0)));
    }

    [Test]
    public void NetworkGraphAggregatesUpdateOnAddAndRemove()
    {
        var graph = new NetworkGraph();
        Assert.True(graph.AddNode(new Int3(0, 0, 0), 1, 10, PosX));
        Assert.True(graph.AddNode(new Int3(1, 0, 0), 2, 5, NegX));
        long id = graph.NetworkOf(new Int3(0, 0, 0));

        Assert.True(graph.TryGetNetwork(id, out NetworkInfo info));
        Assert.Equal(2, info.NodeCount);
        Assert.Equal(10L, info.CapacityOf(1));
        Assert.Equal(5L, info.CapacityOf(2));

        Assert.True(graph.RemoveNode(new Int3(0, 0, 0)));
        Assert.True(graph.TryGetNetwork(graph.NetworkOf(new Int3(1, 0, 0)), out info));
        Assert.Equal(1, info.NodeCount);
        Assert.Equal(0L, info.CapacityOf(1));
        Assert.Equal(5L, info.CapacityOf(2));
    }

    [Test]
    public void NetworkGraphReportsChangeNotifications()
    {
        var graph = new NetworkGraph();
        var changes = new List<NetworkChange>();

        Assert.True(graph.AddNode(new Int3(0, 0, 0), 0, 1, AllSides));
        graph.DrainChanges(changes);
        Assert.Equal(1, changes.Count);
        Assert.Equal(NetworkChangeKind.Created, changes[0].Kind);

        Assert.True(graph.RemoveNode(new Int3(0, 0, 0)));
        changes.Clear();
        graph.DrainChanges(changes);
        Assert.Equal(1, changes.Count);
        Assert.Equal(NetworkChangeKind.Removed, changes[0].Kind);
        Assert.Equal(0, graph.NetworkCount);
    }

    [Test]
    public void NetworkGraphRefusesMergeOverMaxNodes()
    {
        var graph = new NetworkGraph(3);
        var changes = new List<NetworkChange>();
        Assert.True(graph.AddNode(new Int3(0, 0, 0), 0, 1, PosX));
        Assert.True(graph.AddNode(new Int3(1, 0, 0), 0, 1, Line));
        Assert.True(graph.AddNode(new Int3(3, 0, 0), 0, 1, NegX));
        Assert.False(graph.AddNode(new Int3(2, 0, 0), 0, 1, Line));
        Assert.Equal(3, graph.NodeCount);
        Assert.Equal(2, graph.NetworkCount);

        graph.DrainChanges(changes);
        bool overflowed = false;
        foreach (NetworkChange change in changes)
        {
            if (change.Kind == NetworkChangeKind.Overflow)
            {
                overflowed = true;
            }
        }
        Assert.True(overflowed);
    }

    [Test]
    public void NetworkGraphIsDeterministic()
    {
        var first = new NetworkGraph();
        var second = new NetworkGraph();
        var ids1 = new List<long>();
        var ids2 = new List<long>();

        for (int x = 0; x < 12; x++)
        {
            Assert.True(first.AddNode(new Int3(x * 2, x, -x), 0, x, AllSides));
            Assert.True(second.AddNode(new Int3(x * 2, x, -x), 0, x, AllSides));
        }
        for (int x = 2; x < 10; x += 3)
        {
            Assert.True(first.RemoveNode(new Int3(x * 2, x, -x)));
            Assert.True(second.RemoveNode(new Int3(x * 2, x, -x)));
        }

        first.GetNetworkIds(ids1);
        second.GetNetworkIds(ids2);
        Assert.SequenceEqual(ids1, ids2);
        for (int x = 0; x < 12; x++)
        {
            Int3 cell = new Int3(x * 2, x, -x);
            Assert.Equal(first.NetworkOf(cell), second.NetworkOf(cell));
        }
    }

    [Test]
    public void NetworkGraphRejectsInvalidInput()
    {
        var graph = new NetworkGraph();
        Assert.False(graph.AddNode(new Int3(0, 0, 0), 16, 1, AllSides));
        Assert.False(graph.AddNode(new Int3(0, 0, 0), 0, 1, 0x40));
        Assert.True(graph.AddNode(new Int3(0, 0, 0), 0, 1, AllSides));
        Assert.False(graph.AddNode(new Int3(0, 0, 0), 0, 1, AllSides));
        Assert.False(graph.RemoveNode(new Int3(9, 9, 9)));
        Assert.Equal(1, graph.NodeCount);
    }

    [Test]
    public void NetworkGraphLargeLineRemovalIsFast()
    {
        var graph = new NetworkGraph();
        var stopwatch = Stopwatch.StartNew();
        AddLine(graph, 0, 9999);
        Assert.True(graph.RemoveNode(new Int3(5000, 0, 0)));
        stopwatch.Stop();

        Assert.Equal(2, graph.NetworkCount);
        Assert.True(stopwatch.ElapsedMilliseconds < 200, $"took {stopwatch.ElapsedMilliseconds} ms");
    }
}
