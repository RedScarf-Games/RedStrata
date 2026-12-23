using System;
using RedStrata.Net;
using RedStrata.Net.Handshake;
using RedStrata.Net.Security;
using RedStrata.Net.Tests.Support;
using RedStrata.Testing;

namespace RedStrata.Net.Tests;

/// <summary>End-to-end secure handshake flows over the in-memory pump.</summary>
public sealed class HandshakeTests
{
    private static readonly NetAddress SpoofAddress = NetAddress.Sim(3, 4001);

    /// <summary>Matching keys complete on both sides with usable protectors.</summary>
    [Test]
    public void HandshakeCompletesWithMatchingKeys()
    {
        using var rig = new HandshakeRig();
        rig.Start();
        rig.RunUntilDone(10000);

        Assert.Equal(HandshakeStatus.Complete, rig.ClientResult.Status);
        Assert.NotNull(rig.ServerSession);
        HandshakeSession client = rig.ClientResult.Session!;
        HandshakeSession server = rig.ServerSession!;
        Assert.Equal(client.SessionToken, server.SessionToken);
        Assert.True(client.ConnectPayload.Span.SequenceEqual(HandshakeRig.DefaultPayload), "server payload");
        Assert.True(server.ConnectPayload.Span.SequenceEqual(HandshakeRig.DefaultPayload), "client payload");
        Assert.True(client.PeerIdentity.Span.SequenceEqual(rig.ServerKey.PublicKey), "peer identity");
    }

    /// <summary>Packets sealed by one side open on the other, in both directions.</summary>
    [Test]
    public void SessionProtectorsInteroperate()
    {
        using var rig = new HandshakeRig();
        rig.Start();
        rig.RunUntilDone(10000);
        HandshakeSession client = rig.ClientResult.Session!;
        HandshakeSession server = rig.ServerSession!;
        byte[] header = { 0xAA, 0xBB };
        byte[] plain = { 1, 2, 3, 4, 5, 6, 7, 8 };

        byte[] sealed1 = new byte[plain.Length + client.SendProtector.Overhead];
        Assert.True(client.SendProtector.Seal(1, header, plain, sealed1, out int w1), "client seal");
        byte[] opened1 = new byte[plain.Length];
        Assert.True(server.ReceiveProtector.Open(1, header, sealed1.AsSpan(0, w1), opened1, out int o1), "server open");
        Assert.True(opened1.AsSpan(0, o1).SequenceEqual(plain), "c2s round trip");

        byte[] sealed2 = new byte[plain.Length + server.SendProtector.Overhead];
        Assert.True(server.SendProtector.Seal(1, header, plain, sealed2, out int w2), "server seal");
        byte[] opened2 = new byte[plain.Length];
        Assert.True(client.ReceiveProtector.Open(1, header, sealed2.AsSpan(0, w2), opened2, out int o2), "client open");
        Assert.True(opened2.AsSpan(0, o2).SequenceEqual(plain), "s2c round trip");
    }

    /// <summary>A ClientHello without a cookie gets a cookie reply and never a ServerHello.</summary>
    [Test]
    public void HelloWithoutCookieGetsCookieReplyOnly()
    {
        using var rig = new HandshakeRig();
        var capture = new CaptureOutput();
        byte[] random = new byte[HandshakeWire.RandomSize];
        byte[] pub = new byte[HandshakeWire.PublicKeySize];
        byte[] hello = new byte[HandshakeWire.MinHelloSize];
        HandshakeWire.WriteHello(hello, HandshakeWire.TypeClientHello, HandshakeRig.ProtocolId, 1, random, pub, ReadOnlySpan<byte>.Empty);

        rig.Server.Process(HandshakeRig.ClientAddress, hello, 0, capture);

        Assert.Equal(1, capture.Sent.Count);
        Assert.Equal((int)HandshakeWire.TypeCookie, (int)capture.Sent[0].Data[0]);
        Assert.True(capture.Sent[0].Data.Length <= hello.Length, "amplification bound");
    }

    /// <summary>A cookie replayed from another address does not earn a ServerHello; the same cookie from the true address does.</summary>
    [Test]
    public void SpoofedAddressCookieIsRejected()
    {
        using var rig = new HandshakeRig();
        var capture = new CaptureOutput();
        byte[] random = new byte[HandshakeWire.RandomSize];
        random[0] = 7;
        using IKeyAgreement agreement = BclCryptoProvider.Instance.CreateKeyAgreement();
        byte[] pub = agreement.PublicKey.ToArray();
        byte[] hello = new byte[HandshakeWire.MinHelloSize];
        HandshakeWire.WriteHello(hello, HandshakeWire.TypeClientHello, HandshakeRig.ProtocolId, 1, random, pub, ReadOnlySpan<byte>.Empty);
        rig.Server.Process(HandshakeRig.ClientAddress, hello, 0, capture);
        byte[] cookie = capture.Sent[0].Data.AsSpan(3, HandshakeWire.CookieSize).ToArray();

        byte[] withCookie = new byte[HandshakeWire.MinHelloSize];
        HandshakeWire.WriteHello(withCookie, HandshakeWire.TypeClientHelloCookie, HandshakeRig.ProtocolId, 1, random, pub, cookie);

        var spoofed = new CaptureOutput();
        rig.Server.Process(SpoofAddress, withCookie, 0, spoofed);
        Assert.True(!HasType(spoofed, HandshakeWire.TypeServerHello), "spoofed address must not get ServerHello");

        var genuine = new CaptureOutput();
        rig.Server.Process(HandshakeRig.ClientAddress, withCookie, 0, genuine);
        Assert.True(HasType(genuine, HandshakeWire.TypeServerHello), "control: genuine address gets ServerHello");
    }

    /// <summary>A client on the wrong protocol version fails with VersionMismatch.</summary>
    [Test]
    public void VersionMismatchFails()
    {
        var cfg = HandshakeRig.DefaultConfig(protocolVersion: 2);
        using var rig = new HandshakeRig(clientConfig: cfg);
        rig.Start();
        rig.RunUntilDone(10000);

        Assert.Equal(HandshakeStatus.Failed, rig.ClientResult.Status);
        Assert.Equal(NetReason.VersionMismatch, rig.ClientResult.Reason);
    }

    /// <summary>Admission refusal reaches the client as ServerFull.</summary>
    [Test]
    public void AdmissionRejectFails()
    {
        using var rig = new HandshakeRig(admission: (a, p) => NetReason.ServerFull);
        rig.Start();
        rig.RunUntilDone(10000);

        Assert.Equal(HandshakeStatus.Failed, rig.ClientResult.Status);
        Assert.Equal(NetReason.ServerFull, rig.ClientResult.Reason);
    }

    /// <summary>A client pinned to a different server key refuses the session.</summary>
    [Test]
    public void WrongPinFailsAuth()
    {
        using var other = EcdsaIdentityKey.Generate();
        byte[] wrongPin = PinnedTrustStore.Fingerprint(BclCryptoProvider.Instance, other.PublicKey);
        var trust = new PinnedTrustStore(BclCryptoProvider.Instance, HandshakeRig.ServerAddress, wrongPin);
        using var rig = new HandshakeRig(trust: trust);
        rig.Start();
        rig.RunUntilDone(10000);

        Assert.Equal(HandshakeStatus.Failed, rig.ClientResult.Status);
        Assert.Equal(NetReason.AuthFailed, rig.ClientResult.Reason);
    }

    /// <summary>TOFU learns the first server key; a changed key on the same address fails.</summary>
    [Test]
    public void TofuRejectsChangedServerKey()
    {
        var tofu = new TofuTrustStore();
        using (var first = new HandshakeRig(trust: tofu))
        {
            first.Start();
            first.RunUntilDone(10000);
            Assert.Equal(HandshakeStatus.Complete, first.ClientResult.Status);
        }
        Assert.Equal(1, tofu.Count);

        using var second = new HandshakeRig(trust: tofu);
        second.Start();
        second.RunUntilDone(10000);
        Assert.Equal(HandshakeStatus.Failed, second.ClientResult.Status);
        Assert.Equal(NetReason.AuthFailed, second.ClientResult.Reason);
    }

    /// <summary>A flipped byte in the ServerHello signature region fails the client.</summary>
    [Test]
    public void TamperedServerHelloFailsAuth()
    {
        using var rig = new HandshakeRig();
        rig.Pump.Filter = (from, to, data) =>
        {
            if (data.Length > 200 && data[0] == HandshakeWire.TypeServerHello)
            {
                data[200] ^= 0x01;
            }
            return data;
        };
        rig.Start();
        rig.RunUntilDone(10000);

        Assert.Equal(HandshakeStatus.Failed, rig.ClientResult.Status);
        Assert.Equal(NetReason.AuthFailed, rig.ClientResult.Reason);
    }

    /// <summary>A tampered ClientFinish never completes the server side.</summary>
    [Test]
    public void TamperedClientFinishDoesNotComplete()
    {
        using var rig = new HandshakeRig();
        rig.Pump.Filter = (from, to, data) =>
        {
            if (data.Length > 36 && data[0] == HandshakeWire.TypeClientFinish)
            {
                data[36] ^= 0x80;
            }
            return data;
        };
        rig.Start();
        rig.RunUntilDone(3000);

        Assert.Null(rig.ServerSession);
    }

    /// <summary>The handshake survives 20 percent datagram loss with retransmission.</summary>
    [Test]
    public void HandshakeSurvivesTwentyPercentLoss()
    {
        var cfg = HandshakeRig.DefaultConfig(handshakeTimeoutMs: 30000);
        using var rig = new HandshakeRig(serverConfig: cfg, clientConfig: cfg, lossPercent: 20);
        int seen = 0; // drop the first two datagrams so loss always occurs
        rig.Pump.Filter = (from, to, data) => seen++ < 2 ? null : data;
        rig.Start();
        rig.RunUntilDone(30000);

        Assert.Equal(HandshakeStatus.Complete, rig.ClientResult.Status);
        Assert.True(rig.Pump.Dropped > 0, "loss must have occurred");
    }

    /// <summary>With every datagram dropped the client times out.</summary>
    [Test]
    public void TotalLossTimesOut()
    {
        var cfg = HandshakeRig.DefaultConfig(handshakeTimeoutMs: 2000);
        using var rig = new HandshakeRig(clientConfig: cfg);
        rig.Pump.Filter = (from, to, data) => null;
        rig.Start();
        rig.RunUntilDone(10000);

        Assert.Equal(HandshakeStatus.Failed, rig.ClientResult.Status);
        Assert.Equal(NetReason.HandshakeTimeout, rig.ClientResult.Reason);
    }

    private static bool HasType(CaptureOutput capture, byte type)
    {
        foreach (var (_, data) in capture.Sent)
        {
            if (data.Length > 0 && data[0] == type)
            {
                return true;
            }
        }
        return false;
    }
}

/// <summary>Replay window and AEAD packet protection checks.</summary>
public sealed class HandshakeProtectionTests
{
    /// <summary>Duplicates are rejected and in-window out-of-order packets are accepted.</summary>
    [Test]
    public void ReplayWindowAcceptsOutOfOrderAndRejectsDuplicates()
    {
        var window = new ReplayWindow();
        Assert.Equal(ReplayResult.Accepted, window.Check(1100));
        Assert.Equal(ReplayResult.Accepted, window.Check(1000));
        Assert.Equal(ReplayResult.Duplicate, window.Check(1000));
    }

    /// <summary>Packets older than the window are rejected.</summary>
    [Test]
    public void ReplayWindowRejectsTooOld()
    {
        var window = new ReplayWindow();
        Assert.Equal(ReplayResult.Accepted, window.Check(1100));
        Assert.Equal(ReplayResult.TooOld, window.Check(10));
    }

    /// <summary>Tampered ciphertext fails to open.</summary>
    [Test]
    public void AeadRejectsTamperedCiphertext()
    {
        using var protector = NewProtector(out byte[] key);
        byte[] header = { 1 };
        byte[] plain = { 9, 9, 9, 9 };
        byte[] sealed1 = new byte[plain.Length + protector.Overhead];
        Assert.True(protector.Seal(5, header, plain, sealed1, out int w), "seal");
        sealed1[0] ^= 0x01;
        Assert.True(!protector.Open(5, header, sealed1.AsSpan(0, w), new byte[plain.Length], out _), "tamper must fail");
    }

    /// <summary>Opening with the wrong sequence number fails.</summary>
    [Test]
    public void AeadRejectsWrongSequence()
    {
        using var protector = NewProtector(out _);
        byte[] plain = { 4, 5, 6 };
        byte[] sealed1 = new byte[plain.Length + protector.Overhead];
        Assert.True(protector.Seal(5, ReadOnlySpan<byte>.Empty, plain, sealed1, out int w), "seal");
        Assert.True(!protector.Open(6, ReadOnlySpan<byte>.Empty, sealed1.AsSpan(0, w), new byte[plain.Length], out _), "wrong sequence");
    }

    private static AeadPacketProtector NewProtector(out byte[] key)
    {
        key = new byte[16];
        for (int i = 0; i < key.Length; i++)
        {
            key[i] = (byte)(i * 11 + 3);
        }
        IAead aead = BclCryptoProvider.Instance.CreateAead(key);
        return new AeadPacketProtector(aead, new byte[] { 0x10, 0x20, 0x30, 0x40 });
    }
}
