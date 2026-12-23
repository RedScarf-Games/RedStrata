using System;
using System.Globalization;
using System.IO;
using System.Net;
using System.Threading;
using RedStrata.Assets;
using RedStrata.Core.Diagnostics;
using RedStrata.Core.IO;
using RedStrata.Net;
using RedStrata.Net.Security;
using RedStrata.Server;
using RedStrata.Server.BuiltIn;
using RedStrata.Server.Identity;
using Terraces;
using Terraces.Server;

// Terraces.Server <world directory> [<address:port>] [<seconds>] [--smooth]
// Without an address only programs on this machine can join. 0.0.0.0 opens it to the network. With --smooth the ground has slopes instead of
// steps, and the clients need --smooth too. Ctrl+C saves and ends it.
bool smooth = args.Length > 1 && args[^1] == "--smooth";
if (smooth) args = args[..^1];
var address = NetAddress.FromIp(new IPEndPoint(IPAddress.Loopback, Visitor.Port));
int seconds = 0;
if (args.Length is < 1 or > 3
    || (args.Length > 1 && !NetAddress.TryParse(args[1], Visitor.Port, out address))
    || (args.Length > 2 && !int.TryParse(args[2], NumberStyles.None, CultureInfo.InvariantCulture, out seconds)))
{
    Console.Error.WriteLine("Terraces.Server <world directory> [<address:port>] [<seconds to run>] [--smooth]");
    return 2;
}

string directory = Path.GetFullPath(args[0]);
Directory.CreateDirectory(directory);
(ISigningKey key, string fingerprint) = ServerIdentity.LoadOrCreate(new PhysicalFileSystem(), Path.Combine(directory, "identity.key"), BclCryptoProvider.Instance);
var log = new Logger(new ConsoleLogSink(Console.Out), "server");
using AssetPack pack = AssetPack.Open(Path.Combine(AppContext.BaseDirectory, Village.PackPath));
GameServerOptions options = VillageModule.Options(directory, key, smooth, out Land land);
using var socket = new UdpDatagramSocket(address.EndPoint!);
using var server = new GameServer(options, socket, new MonotonicClock(), [new VillageModule(land, pack)], log);
Console.WriteLine($"Join with: Terraces --join {NetAddress.Format(address, Convert.FromHexString(fingerprint))} --name <name>{(smooth ? " --smooth" : "")}");

using var stop = new CancellationTokenSource();
if (seconds > 0) stop.CancelAfter(TimeSpan.FromSeconds(seconds));
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    stop.Cancel();
};
server.Run(stop.Token);
return 0;
