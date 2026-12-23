using System;
using System.IO;
using System.Text;
using RedStrata.Net.Security;
using RedStrata.Server.Identity;
using RedStrata.Testing;

namespace RedStrata.Server.Tests;

/// <summary>Tests for <see cref="ServerIdentity"/> persistence.</summary>
public sealed class ServerIdentityTests
{
    private const string Path = "$cfg/identity.key";

    [Test]
    public void CreateThenReloadGivesSameFingerprint()
    {
        var crypto = new BclCryptoProvider();
        var fs = new MemFileSystem();
        var (key1, fp1) = ServerIdentity.LoadOrCreate(fs, Path, crypto);
        Assert.True(fs.FileExists(Path));
        Assert.Equal(ServerIdentity.FileSize, fs.Files[Path].Length);
        var (key2, fp2) = ServerIdentity.LoadOrCreate(fs, Path, crypto);
        Assert.Equal(fp1, fp2);
        key1.Dispose();
        key2.Dispose();
    }

    [Test]
    public void FingerprintIsLowercaseHexSha256()
    {
        var crypto = new BclCryptoProvider();
        var fs = new MemFileSystem();
        var (key, fp) = ServerIdentity.LoadOrCreate(fs, Path, crypto);
        Assert.Equal(64, fp.Length);
        foreach (var c in fp)
        {
            Assert.True((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f'), "non-hex char in fingerprint");
        }
        Assert.Equal(fp, ServerIdentity.Fingerprint(key.PublicKey, crypto));
        key.Dispose();
    }

    [Test]
    public void CorruptFileIsErrorAndUntouched()
    {
        var crypto = new BclCryptoProvider();
        var fs = new MemFileSystem();
        var (key, _) = ServerIdentity.LoadOrCreate(fs, Path, crypto);
        key.Dispose();
        var bytes = fs.Files[Path];
        bytes[bytes.Length - 1] ^= 0xFF;
        var before = (byte[])bytes.Clone();
        Assert.Throws<InvalidDataException>(() => ServerIdentity.LoadOrCreate(fs, Path, crypto));
        Assert.SequenceEqual(before, fs.Files[Path]);
    }

    [Test]
    public void WrongMagicIsRejected()
    {
        var crypto = new BclCryptoProvider();
        var fs = new MemFileSystem();
        fs.Files[Path] = Encoding.ASCII.GetBytes(new string('x', ServerIdentity.FileSize));
        Assert.Throws<InvalidDataException>(() => ServerIdentity.LoadOrCreate(fs, Path, crypto));
    }
}
