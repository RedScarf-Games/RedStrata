using System;
using RedStrata.App;
using RedStrata.Assets;
using RedStrata.Client;
using RedStrata.Net;
using RedStrata.Replication.Session;

namespace Terraces;

// All that the app does in another way when it plays on a server.
public partial class TerracesApp
{
    private static readonly LaunchOption JoinOption = new("--join", "address:port#key", "Plays on a server, which shows this address when it starts.");
    private static readonly LaunchOption NameOption = new("--name", "name", "The server keeps your place under it. Default: Player.");

    private RemoteVillage? _remote;

    /// <summary>Joins the server at an address and waits until the land around the player is there. True when it is.</summary>
    private bool Join(string address)
    {
        if (_remote is null && !TryConnect(address)) return false;
        _remote!.Update(focus: null);
        if (_remote.World.Rejected == SessionRejectReason.ContentMismatch)
        {
            return GiveUp($"The server has another version of the land. {(_smooth ? "If it has steps, leave out" : "If it has slopes, add")} {SmoothOption.Name}.");
        }

        if (_remote.World.CloseReason is { } reason) return GiveUp(reason);
        if (_remote.World.State != RemoteState.Playing) return false;
        _camera.Focus = _remote.Self.Position;
        return true;
    }

    private bool TryConnect(string address)
    {
        if (!NetAddress.TryParse(address, Visitor.Port, out NetAddress server, out byte[]? key) || key is null)
        {
            return GiveUp($"{JoinOption.Name} needs the whole address that the server shows, with # and the 64 digits of its key.");
        }

        LoadingText = $"Joining {server}...";
        using AssetPack pack = OpenPack();
        try
        {
            var options = RemoteVillage.Options(server, key, Launch.ValueOf(NameOption) ?? "Player", _smooth, out Land land) with
            {
                ViewRadius = ViewRadius,
                WorkerThreads = Platform.WorkerThreads,
                Logger = Log,
            };
            _remote = Own(new RemoteVillage(options, land, pack));
        }
        catch (ArgumentException)
        {
            return GiveUp("The name is too long."); // Nothing else here comes from the player.
        }

        return true;
    }

    /// <summary>Ends the game. The player sees why.</summary>
    private bool GiveUp(string reason)
    {
        Fail(reason);
        Quit();
        return false;
    }
}
