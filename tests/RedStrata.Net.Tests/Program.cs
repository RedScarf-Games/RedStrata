using System;
using System.Text;
using RedStrata.Net;
using RedStrata.Net.Security;
using RedStrata.Testing;

return TestRunner.Run(typeof(CryptoTests).Assembly, args);

/// <summary>Crypto primitives behind <see cref="ICryptoProvider"/>.</summary>
public sealed class CryptoTests
{
    [Test]
    public void AeadRoundTripAndTamperDetection()
    {
        var key = new byte[16];
        for (int i = 0; i < key.Length; i++) key[i] = (byte)(i + 7);
        var nonce = new byte[12];
        var aad = Encoding.ASCII.GetBytes("header");
        var msg = Encoding.ASCII.GetBytes("hello redstrata");

        using var aead = BclCryptoProvider.Instance.CreateAead(key);
        var ct = new byte[msg.Length];
        var tag = new byte[16];
        aead.Seal(nonce, aad, msg, ct, tag);

        var pt = new byte[msg.Length];
        Assert.True(aead.Open(nonce, aad, ct, tag, pt));
        Assert.SequenceEqual<byte>(msg, pt);

        ct[0] ^= 1;
        Assert.False(aead.Open(nonce, aad, ct, tag, pt));
        ct[0] ^= 1;
        aad[0] ^= 1;
        Assert.False(aead.Open(nonce, aad, ct, tag, pt));
    }

    [Test]
    public void EcdsaSignVerifyRejectsTamperedData()
    {
        using var key = BclCryptoProvider.Instance.CreateSigningKey();
        var data = Encoding.ASCII.GetBytes("transcript");
        var sig = new byte[64];
        Assert.Equal(64, key.Sign(data, sig));
        Assert.True(BclCryptoProvider.Instance.Verify(key.PublicKey, data, sig));
        data[0] ^= 1;
        Assert.False(BclCryptoProvider.Instance.Verify(key.PublicKey, data, sig));
    }

    [Test]
    public void EcdhBothSidesAgree()
    {
        using var a = BclCryptoProvider.Instance.CreateKeyAgreement();
        using var b = BclCryptoProvider.Instance.CreateKeyAgreement();
        var sa = new byte[32];
        var sb = new byte[32];
        Assert.True(a.Agree(b.PublicKey, sa));
        Assert.True(b.Agree(a.PublicKey, sb));
        Assert.SequenceEqual<byte>(sa, sb);
    }

    [Test]
    public void HkdfIsDeterministicAndInfoSeparated()
    {
        var ikm = new byte[32];
        var salt = new byte[32];
        var k1 = new byte[16];
        var k2 = new byte[16];
        var k3 = new byte[16];
        BclCryptoProvider.Instance.Hkdf(ikm, salt, Encoding.ASCII.GetBytes("c2s key"), k1);
        BclCryptoProvider.Instance.Hkdf(ikm, salt, Encoding.ASCII.GetBytes("c2s key"), k2);
        BclCryptoProvider.Instance.Hkdf(ikm, salt, Encoding.ASCII.GetBytes("s2c key"), k3);
        Assert.SequenceEqual<byte>(k1, k2);
        Assert.NotEqual(Convert.ToHexString(k1), Convert.ToHexString(k3));
    }

    [Test]
    public void InsecureProviderRequiresAcknowledgement()
    {
        Assert.Throws<InvalidOperationException>(() => new InsecureCryptoProvider(false));
        Assert.False(new InsecureCryptoProvider(true).IsSecure);
    }
}

/// <summary>Address value semantics and encoding.</summary>
public sealed class NetAddressTests
{
    [Test]
    public void SimAddressesRoundTripAndCompare()
    {
        var a = NetAddress.Sim(0x0A000001, 7777);
        var b = NetAddress.Sim(0x0A000001, 7777);
        var c = NetAddress.Sim(0x0A000002, 7777);
        Assert.True(a == b);
        Assert.True(a != c);
        Assert.Equal(7777, a.Port);
        Assert.False(a.IsIp);
        Assert.Equal(9, a.WriteBytes(new byte[19]));
    }

    [Test]
    public void BroadcastFlagIsReported()
    {
        Assert.True(NetAddress.SimBroadcast(7777).HostIsBroadcast);
        Assert.False(NetAddress.Sim(1, 7777).HostIsBroadcast);
    }
}

/// <summary>SimulatedNetwork delivery behaviour under controlled conditions.</summary>
public sealed class SimulatedNetworkTests
{
    [Test]
    public void DeliversAfterLatencyOnly()
    {
        var net = new SimulatedNetwork(new SimulatedNetworkOptions { LatencyMs = 50 });
        using var s1 = net.CreateEndpoint(1000);
        using var s2 = net.CreateEndpoint(2000);
        var buf = new byte[64];
        Assert.True(s1.Send(new byte[] { 1, 2, 3 }, s2.LocalAddress));
        Assert.Equal(-1, s2.Receive(buf, out _));
        net.Advance(49);
        Assert.Equal(-1, s2.Receive(buf, out _));
        net.Advance(1);
        Assert.Equal(3, s2.Receive(buf, out var from));
        Assert.True(from == s1.LocalAddress);
    }

    [Test]
    public void FullLossDropsEverything()
    {
        var net = new SimulatedNetwork(new SimulatedNetworkOptions { Loss = 1.0 });
        using var s1 = net.CreateEndpoint(1000);
        using var s2 = net.CreateEndpoint(2000);
        var buf = new byte[64];
        for (int i = 0; i < 20; i++) s1.Send(new byte[] { (byte)i }, s2.LocalAddress);
        net.Advance(1000);
        Assert.Equal(-1, s2.Receive(buf, out _));
    }

    [Test]
    public void OversizedDatagramIsRejected()
    {
        var net = new SimulatedNetwork();
        using var s1 = net.CreateEndpoint(1000);
        Assert.False(s1.Send(new byte[1501], NetAddress.Sim(1, 2000)));
    }
}
