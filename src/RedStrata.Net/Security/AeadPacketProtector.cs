using System;
using System.Buffers.Binary;
using RedStrata.Net;

namespace RedStrata.Net.Security;

/// <summary>
/// AEAD packet protector over an <see cref="IAead"/>. The 12-byte nonce is a 4-byte direction salt
/// followed by the 8-byte big-endian sequence number. The packet header is authenticated as AAD.
/// Wire output is ciphertext followed by a 16-byte tag. Allocation-free.
/// </summary>
public sealed class AeadPacketProtector : IPacketProtector
{
    /// <summary>Bytes added to each sealed packet (the AEAD tag).</summary>
    public const int TagSize = 16;

    private readonly IAead _aead;
    private readonly byte _s0, _s1, _s2, _s3;
    private bool _disposed;

    /// <summary>Creates a protector. <paramref name="salt4"/> must be exactly 4 bytes.</summary>
    public AeadPacketProtector(IAead aead, ReadOnlySpan<byte> salt4)
    {
        if (aead is null) throw new ArgumentNullException(nameof(aead));
        if (salt4.Length != 4) throw new ArgumentException("Salt must be 4 bytes.", nameof(salt4));
        _aead = aead;
        _s0 = salt4[0]; _s1 = salt4[1]; _s2 = salt4[2]; _s3 = salt4[3];
    }

    /// <inheritdoc/>
    public int Overhead => TagSize;

    /// <inheritdoc/>
    public bool Seal(ulong sequence, ReadOnlySpan<byte> header, ReadOnlySpan<byte> plaintext, Span<byte> destination, out int written)
    {
        written = 0;
        if (_disposed) return false;
        int total = plaintext.Length + TagSize;
        if (destination.Length < total) return false;

        Span<byte> nonce = stackalloc byte[12];
        BuildNonce(sequence, nonce);
        _aead.Seal(nonce, header, plaintext, destination.Slice(0, plaintext.Length), destination.Slice(plaintext.Length, TagSize));
        written = total;
        return true;
    }

    /// <inheritdoc/>
    public bool Open(ulong sequence, ReadOnlySpan<byte> header, ReadOnlySpan<byte> ciphertext, Span<byte> destination, out int written)
    {
        written = 0;
        if (_disposed || ciphertext.Length < TagSize) return false;
        int bodyLength = ciphertext.Length - TagSize;
        if (destination.Length < bodyLength) return false;

        Span<byte> nonce = stackalloc byte[12];
        BuildNonce(sequence, nonce);
        if (!_aead.Open(nonce, header, ciphertext.Slice(0, bodyLength), ciphertext.Slice(bodyLength, TagSize), destination.Slice(0, bodyLength)))
        {
            return false;
        }
        written = bodyLength;
        return true;
    }

    private void BuildNonce(ulong sequence, Span<byte> nonce)
    {
        nonce[0] = _s0; nonce[1] = _s1; nonce[2] = _s2; nonce[3] = _s3;
        BinaryPrimitives.WriteUInt64BigEndian(nonce.Slice(4), sequence);
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _aead.Dispose();
    }
}
