using System;
using System.Net;
using RedStrata.Testing;

namespace RedStrata.Net.Tests;

public sealed class NetAddressParseTests
{
    private const string Hex = "00112233445566778899aabbccddeeff00112233445566778899AABBCCDDEEFF";

    [Test]
    public void ParsesAddresses()
    {
        (string Text, string Address, int Port)[] good =
        {
            ("127.0.0.1", "127.0.0.1", 27500),
            ("192.168.1.20:1", "192.168.1.20", 1),
            ("255.255.255.255:65535", "255.255.255.255", 65535),
            ("0.0.0.0:080", "0.0.0.0", 80),
            ("::1", "::1", 27500),
            ("[::1]", "::1", 27500),
            ("[::1]:27501", "::1", 27501),
            ("2001:db8::5:80", "2001:db8::5:80", 27500),
            ("[::ffff:10.0.0.1]:5", "::ffff:10.0.0.1", 5),
            ("fe80::1%3", "fe80::1%3", 27500),
            ("[fe80::1%3]:9", "fe80::1%3", 9),
        };
        foreach ((string text, string ip, int port) in good)
        {
            Assert.True(NetAddress.TryParse(text, 27500, out NetAddress address), text);
            NetAddress expected = NetAddress.FromIp(new IPEndPoint(IPAddress.Parse(ip), port));
            Assert.Equal(expected, address);

            Assert.True(NetAddress.TryParse(address.ToString(), 0, out NetAddress again), address.ToString());
            Assert.Equal(address, again);
        }
    }

    [Test]
    public void RejectsBadText()
    {
        string?[] bad =
        {
            null, "", " ", "localhost", "example.com:80", " 127.0.0.1", "127.0.0.1 ", "127.0.0.1\0", "1", "127.1",
            "1.2.3", "1.2.3.4.5", "1..3.4", "1.2.3.", ".1.2.3", "256.0.0.1", "0x7f.0.0.1", "0x7f.1", "010.0.0.1",
            "1.2.3.4:", ":80", "1.2.3.4:0", "1.2.3.4:65536", "1.2.3.4:99999999999999999999", "1.2.3.4:+80",
            "1.2.3.4:-1", "1.2.3.4: 80", "1.2.3.4:80\0", "1.2.3.4:\u0661", "[1.2.3.4]:80", "[]", "[]:80", "[::1",
            "::1]", "[::1]:", "[::1]80", "[::1]:0", "[[::1]]:80", "[::1]:80:90", "::1/64", "::g", ":::", "::1%",
            "fe80::1% 3", "::ffff:127.1", "::ffff:010.0.0.1", "#" + Hex, "1.2.3.4#", "1.2.3.4#" + Hex[1..],
            "1.2.3.4#" + Hex + "0", "1.2.3.4#g" + Hex[1..], "1.2.3.4##" + Hex[1..], "1.2.3.4#" + Hex + "#",
            new string('1', 100_000), new string(':', 200), "\ud800", "%", "[", "]", "#",
        };
        foreach (string? text in bad)
        {
            Assert.False(NetAddress.TryParse(text, 27500, out NetAddress address, out byte[]? fingerprint), text ?? "null");
            Assert.Equal(default(NetAddress), address);
            Assert.True(fingerprint is null, text ?? "null");
        }
    }

    [Test]
    public void ReadsFingerprint()
    {
        Assert.True(NetAddress.TryParse("[::1]:7#" + Hex, 27500, out NetAddress address, out byte[]? fingerprint));
        Assert.Equal(7, (int)address.Port);
        Assert.Equal(Hex.ToUpperInvariant(), Convert.ToHexString(fingerprint!));

        Assert.True(NetAddress.TryParse("1.2.3.4", 27500, out _, out byte[]? none));
        Assert.True(none is null);

        Assert.False(NetAddress.TryParse("1.2.3.4#" + Hex, 27500, out NetAddress dropped));
        Assert.Equal(default(NetAddress), dropped);
    }

    [Test]
    public void WhatIsFormattedIsRead()
    {
        byte[] key = Convert.FromHexString(Hex);
        foreach (string text in new[] { "192.168.1.20:27500", "0.0.0.0:1", "[::1]:65535", "[2001:db8::5:80]:9", "[::ffff:10.0.0.1]:5", "[fe80::1%3]:9" })
        {
            Assert.True(NetAddress.TryParse(text, 0, out NetAddress address));
            Assert.Equal(text, NetAddress.Format(address, default));
            string full = NetAddress.Format(address, key);
            Assert.Equal(text + "#" + Hex.ToLowerInvariant(), full);
            Assert.True(NetAddress.TryParse(full, 0, out NetAddress again, out byte[]? fingerprint), full);
            Assert.Equal(address, again);
            Assert.SequenceEqual(key, fingerprint!);
            Assert.True(NetAddress.TryParse(NetAddress.Format(address, default), 0, out again, out fingerprint) && again == address && fingerprint is null);
        }

        NetAddress good = NetAddress.FromIp(new IPEndPoint(IPAddress.Loopback, 5));
        Assert.Throws<ArgumentException>(() => NetAddress.Format(good, new byte[31]));
        Assert.Throws<ArgumentException>(() => NetAddress.Format(good, new byte[33]));
        Assert.Throws<ArgumentException>(() => NetAddress.Format(NetAddress.FromIp(new IPEndPoint(IPAddress.Loopback, 0)), key));
        Assert.Throws<ArgumentException>(() => NetAddress.Format(NetAddress.Sim(1, 5), key));
        Assert.Throws<ArgumentException>(() => NetAddress.Format(default, key));
    }

    [Test]
    public void ZeroDefaultPortRequiresPort()
    {
        Assert.False(NetAddress.TryParse("1.2.3.4", 0, out _));
        Assert.True(NetAddress.TryParse("1.2.3.4:5", 0, out _));
    }
}
