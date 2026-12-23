using System;
using System.Buffers.Binary;
using System.Security.Cryptography;
using RedStrata.Net.Security;

namespace RedStrata.Net.Handshake;

/// <summary>
/// Stateless address-bound cookies: ts(8) || HMAC-SHA256(secret, address || ts || clientRandom).
/// The secret rotates every <see cref="HandshakeWire.CookieRotateMs"/>; the previous secret is still accepted.
/// </summary>
internal sealed class CookieJar
{
    private const int MaxAddressBytes = 19;
    private const int MacSize = 32;
    private readonly byte[] _current = new byte[MacSize];
    private readonly byte[] _previous = new byte[MacSize];
    private bool _started;
    private long _rotatedAtMs;

    /// <summary>Writes a 40-byte cookie for the given address and client random.</summary>
    public void Make(ICryptoProvider crypto, in NetAddress from, ReadOnlySpan<byte> clientRandom, long nowMs, Span<byte> cookie)
    {
        Rotate(nowMs);
        ulong ts = (ulong)nowMs;
        BinaryPrimitives.WriteUInt64LittleEndian(cookie, ts);
        Span<byte> input = stackalloc byte[MaxAddressBytes + 8 + HandshakeWire.RandomSize];
        int length = Bind(from, clientRandom, ts, input);
        crypto.HmacSha256(_current, input.Slice(0, length), cookie.Slice(8, MacSize));
    }

    /// <summary>Returns true when the cookie was issued to this address and random within the lifetime.</summary>
    public bool Validate(ICryptoProvider crypto, in NetAddress from, ReadOnlySpan<byte> clientRandom, ReadOnlySpan<byte> cookie, long nowMs)
    {
        if (cookie.Length != HandshakeWire.CookieSize)
        {
            return false;
        }

        Rotate(nowMs);
        ulong ts = BinaryPrimitives.ReadUInt64LittleEndian(cookie);
        if (ts > (ulong)nowMs)
        {
            return false;
        }

        long age = nowMs - (long)ts;
        if (age > HandshakeWire.CookieLifetimeMs)
        {
            return false;
        }

        Span<byte> input = stackalloc byte[MaxAddressBytes + 8 + HandshakeWire.RandomSize];
        int length = Bind(from, clientRandom, ts, input);
        Span<byte> mac = stackalloc byte[MacSize];
        ReadOnlySpan<byte> tag = cookie.Slice(8, MacSize);

        crypto.HmacSha256(_current, input.Slice(0, length), mac);
        if (CryptographicOperations.FixedTimeEquals(mac, tag))
        {
            return true;
        }

        crypto.HmacSha256(_previous, input.Slice(0, length), mac);
        return CryptographicOperations.FixedTimeEquals(mac, tag);
    }

    private static int Bind(in NetAddress from, ReadOnlySpan<byte> clientRandom, ulong ts, Span<byte> input)
    {
        int addressLength = from.WriteBytes(input);
        BinaryPrimitives.WriteUInt64LittleEndian(input.Slice(addressLength), ts);
        clientRandom.CopyTo(input.Slice(addressLength + 8, HandshakeWire.RandomSize));
        return addressLength + 8 + HandshakeWire.RandomSize;
    }

    private void Rotate(long nowMs)
    {
        if (!_started)
        {
            RandomNumberGenerator.Fill(_current);
            RandomNumberGenerator.Fill(_previous);
            _started = true;
            _rotatedAtMs = nowMs;
            return;
        }

        if (nowMs - _rotatedAtMs < HandshakeWire.CookieRotateMs)
        {
            return;
        }

        _current.CopyTo(_previous, 0);
        RandomNumberGenerator.Fill(_current);
        _rotatedAtMs = nowMs;
    }
}
