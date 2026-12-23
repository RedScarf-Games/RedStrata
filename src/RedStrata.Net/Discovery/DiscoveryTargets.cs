using System;
using System.Collections.Generic;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace RedStrata.Net.Discovery;

/// <summary>
/// Builds the set of addresses a LAN discovery query is sent to: limited broadcast, each IPv4 interface's
/// directed broadcast, and loopback so a server on the same machine answers even where broadcasts are not looped back.
/// </summary>
public static class DiscoveryTargets
{
    /// <summary>Upper bound on the number of targets returned, to bound per-query send cost.</summary>
    public const int MaxTargets = 16;

    /// <summary>Returns the probe targets for <paramref name="port"/>, de-duplicated, limited broadcast first.</summary>
    /// <param name="port">Port the discovery responder answers on (the game port).</param>
    public static List<NetAddress> Build(int port)
    {
        var list = new List<NetAddress>(MaxTargets);
        Add(list, new IPEndPoint(IPAddress.Broadcast, port));
        Add(list, new IPEndPoint(IPAddress.Loopback, port));

        NetworkInterface[] nics;
        try
        {
            nics = NetworkInterface.GetAllNetworkInterfaces();
        }
        catch (NetworkInformationException)
        {
            return list;
        }

        foreach (NetworkInterface nic in nics)
        {
            if (nic.OperationalStatus != OperationalStatus.Up) continue;
            if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
            IPInterfaceProperties props;
            try { props = nic.GetIPProperties(); }
            catch (NetworkInformationException) { continue; }

            foreach (UnicastIPAddressInformation ua in props.UnicastAddresses)
            {
                if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                if (ua.IPv4Mask is null) continue;
                IPAddress? bcast = DirectedBroadcast(ua.Address, ua.IPv4Mask);
                if (bcast is not null) Add(list, new IPEndPoint(bcast, port));
            }
        }
        return list;
    }

    /// <summary>Computes the directed broadcast address for an IPv4 address and mask.</summary>
    public static IPAddress? DirectedBroadcast(IPAddress address, IPAddress mask)
    {
        byte[] a = address.GetAddressBytes();
        byte[] m = mask.GetAddressBytes();
        if (a.Length != 4 || m.Length != 4) return null;
        var b = new byte[4];
        for (int i = 0; i < 4; i++) b[i] = (byte)(a[i] | ~m[i]);
        return new IPAddress(b);
    }

    private static void Add(List<NetAddress> list, IPEndPoint ep)
    {
        if (list.Count >= MaxTargets) return;
        NetAddress candidate = NetAddress.FromIp(ep);
        foreach (NetAddress existing in list)
            if (existing.Equals(candidate)) return;
        list.Add(candidate);
    }
}
