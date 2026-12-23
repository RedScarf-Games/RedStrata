using System;
using System.Collections.Generic;
using RedStrata.Hosting;
using RedStrata.Net;
using RedStrata.Net.Security;
using RedStrata.Server;

namespace RedStrata.Server.Config;

/// <summary>Maps a validated <see cref="ServerConfig"/> onto <see cref="GameServerOptions"/>.</summary>
public static class ServerConfigOptions
{
    /// <summary>
    /// Builds <see cref="GameServerOptions"/> from a validated configuration.
    /// The caller supplies what the config file cannot describe: the hosted world (generator, layout,
    /// materials, root), the identity key with its fingerprint, the crypto provider and the protocol id.
    /// </summary>
    /// <param name="config">Validated configuration from <see cref="ServerConfigLoader"/>.</param>
    /// <param name="hostedWorld">
    /// Hosted world options; the caller chooses root, generator, layout and materials. The tick rate comes from
    /// <paramref name="config"/>.
    /// </param>
    /// <param name="identityKey">Server identity key from <see cref="RedStrata.Server.Identity.ServerIdentity"/>.</param>
    /// <param name="fingerprintHex">Hex fingerprint of the identity key.</param>
    /// <param name="crypto">Crypto provider used by the handshake.</param>
    /// <param name="protocolId">Application protocol id that clients must match.</param>
    /// <param name="contentHash">Hash of the content that only the game knows, see <see cref="GameServerOptions.ContentHash"/>.</param>
    /// <param name="afterStep">Optional callback run after each server step.</param>
    /// <returns>Options ready for the game server.</returns>
    /// <exception cref="ArgumentNullException">A reference argument is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A value does not fit its target type.</exception>
    public static GameServerOptions ToOptions(
        ServerConfig config,
        HostedWorldOptions hostedWorld,
        ISigningKey identityKey,
        string fingerprintHex,
        ICryptoProvider crypto,
        ulong protocolId,
        ulong contentHash,
        Action<GameServer>? afterStep = null) =>
        ToOptions(config, hostedWorld, identityKey, fingerprintHex, crypto, new NetConfig { ProtocolId = protocolId }, contentHash, afterStep);

    /// <summary>
    /// The same with the transport settings that the clients use too, for a game that has a protocol version, channels or limits
    /// of its own. Only <see cref="NetConfig.MaxConnections"/> is not taken from them: it follows <c>maxPlayers</c> of the file.
    /// </summary>
    /// <param name="config">Validated configuration from <see cref="ServerConfigLoader"/>.</param>
    /// <param name="hostedWorld">Hosted world options, as above.</param>
    /// <param name="identityKey">Server identity key from <see cref="RedStrata.Server.Identity.ServerIdentity"/>.</param>
    /// <param name="fingerprintHex">Hex fingerprint of the identity key.</param>
    /// <param name="crypto">Crypto provider used by the handshake.</param>
    /// <param name="net">Transport settings of the game, equal on the clients. It is not changed.</param>
    /// <param name="contentHash">Hash of the content that only the game knows, see <see cref="GameServerOptions.ContentHash"/>.</param>
    /// <param name="afterStep">Optional callback run after each server step.</param>
    /// <returns>Options ready for the game server.</returns>
    /// <exception cref="ArgumentNullException">A reference argument is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A value does not fit its target type.</exception>
    public static GameServerOptions ToOptions(
        ServerConfig config,
        HostedWorldOptions hostedWorld,
        ISigningKey identityKey,
        string fingerprintHex,
        ICryptoProvider crypto,
        NetConfig net,
        ulong contentHash,
        Action<GameServer>? afterStep = null)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(hostedWorld);
        ArgumentNullException.ThrowIfNull(identityKey);
        ArgumentNullException.ThrowIfNull(fingerprintHex);
        ArgumentNullException.ThrowIfNull(crypto);
        ArgumentNullException.ThrowIfNull(net);

        ushort gamePort = ToPort(config.Port, "port");
        ushort lanPort = ToPort(config.LanDiscovery.Port, "lanDiscovery.port");
        int entityBudget = ToInt(config.EntityBudgetBytes, "entityBudgetBytes");

        IReadOnlyList<string> bans = new List<string>(config.BanList);

        return new GameServerOptions
        {
            Name = config.Name,
            MaxPlayers = config.MaxPlayers,
            TickRate = config.TickRate,
            ViewRadiusChunks = config.ViewRadiusChunks,
            EntityBudgetBytes = entityBudget,
            NetConfig = net with { MaxConnections = config.MaxPlayers },
            HostedWorld = hostedWorld with { Simulation = hostedWorld.Simulation with { TickRate = config.TickRate } },
            IdentityKey = identityKey,
            Crypto = crypto,
            Fingerprint = fingerprintHex,
            LanDiscovery = config.LanDiscovery.Enabled,
            LanDiscoveryPort = lanPort,
            GamePort = gamePort,
            AutosaveSeconds = config.AutosaveSeconds,
            BanList = bans,
            ContentHash = contentHash,
            AfterStep = afterStep,
        };
    }

    private static ushort ToPort(int value, string field)
    {
        if (value < 1 || value > ushort.MaxValue)
        {
            throw new ArgumentOutOfRangeException(field, value, "Port must be in [1, 65535].");
        }

        return (ushort)value;
    }

    private static int ToInt(long value, string field)
    {
        if (value < 0 || value > int.MaxValue)
        {
            throw new ArgumentOutOfRangeException(field, value, "Value must fit in a non-negative 32-bit integer.");
        }

        return (int)value;
    }
}
