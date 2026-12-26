# 05 — Networking

## Transport

`RedStrata.Net` sends everything over UDP. Channels are unreliable, unreliable-sequenced (latest wins), reliable-unordered and reliable-ordered. The transport handles acknowledgements, fragmentation, round-trip estimation and a send budget.

A reliable payload is acknowledged only as part of its whole packet, and once acknowledged it is kept until delivered: unfinished messages never expire. Each channel has a send window of 256 messages and `2 x MaxMessageSize` bytes, counted from the oldest unfinished message; `Send` returns false while it is full. The receiver holds at most that many payload bytes per channel. Its buffers are pooled and rounded up to a power of two, so the memory of a channel can be about twice that. A peer that goes beyond the window, or sends an inconsistent fragment or a malformed packet, is told so and disconnected with `ProtocolError`. `Mtu`, `MaxMessageSize` and the channel list must be equal at both ends, so make one `NetConfig` in the project that the client and the server share, and give it to `GameServerOptions` and `RemoteWorldOptions`. The first four channels belong to the engine.

Packets leave when a connection is updated, so one update may send what the send budget earned since the last one, at most 100 ms of it. This burst starts at four datagrams, grows while packets arrive and shrinks when more than one in ten is lost, so that a short router queue is not overrun for long. An acknowledgement waits at most 25 ms or 16 data packets, as far as updates and arriving packets allow.

The same code runs over other sockets: loopback for one process, and `SimulatedNetwork` for tests with loss, delay and reordering. `LanDiscovery` finds servers on the local network; `LanDiscovery.Find` does one search and blocks for it. `NetAddress.TryParse` reads `address:port#fingerprint`, without DNS, and `NetAddress.Format` writes it.

## Handshake

1. The client sends a hello. The server answers with a stateless cookie and stores nothing until the cookie returns.
2. The server signs its hello with an ECDSA key. The client checks the key against a trust store: pinned, or trust on first use.
3. ECDH P-256 and HKDF give the session keys. Packets use AES-GCM with a replay window.

All of it goes through `ICryptoProvider`. `InsecureCryptoProvider` is for tests only.

## Joining

The server compares versions and content before it admits a player. `SessionRejectReason` values:

| Code | Reason | Meaning |
| --- | --- | --- |
| 1 | `VersionMismatch` | The protocol version of the game or the wire format of the engine differs |
| 2 | `ContentMismatch` | The materials, the height range of the world or the `ContentHash` of the game differ |
| 3 | `SchemaMismatch` | The component schema hash differs |
| 4 | `ServerFull` | The server is full |
| 5 | `Banned` | The player is banned |
| 6 | `NameRejected` | The server rejects the player name |
| 7 | `RecordUnavailable` | The saved state of the player cannot be read now. A later join can succeed |
| 8 | `RecordTooNew` | A newer server saved the state of the player. This server leaves it alone |
| 9 | `LoginRefused` | The game refuses the player and says no more |
| 10 | `Kicked` | The server removed the player from the game |
| 11 | `Replaced` | The same player joined over another connection |
| 12 | `LoginTimeout` | The game did not decide in time. A later join can succeed |
| 128 to 255 | from `FirstOfGame` | Reasons of a game. The engine carries them to the client |

[06](06-persistence.md#save-behaviour) has the save rules behind 7 and 8.

**Login.** By default the server knows a player by the name, which anybody can claim. A game sets `GameServerContext.AdmitPlayer` to decide itself. It gets the name, the address and what `RemoteWorldOptions.Login` made on the client, up to 4 KiB, and answers with the id under which the player is stored, or with a reason to refuse. Both ends of a connection have the same 32 secret bytes, the binding, which the handshake derives anew each time. A client that signs them with its key proves who it is, and a server in between cannot use the signature elsewhere. The hook runs on the thread of the server, so it answers at once or returns `JoinDecision.Wait` with a task. The server then goes on, takes the answer when the task ends, and refuses the player after `GameServerOptions.LoginSeconds`, 10 by default.

**A player who is online already.** A second connection with the same id is refused. After a broken connection the player would have to wait until the server notices, so a game whose login proves the player answers `JoinDecision.Accept(id, replace: true)`. The old connection ends with `Replaced`, and the new one goes on with the same state. It needs no free place on the server.

**Removing a player.** `GameServerContext.Kick` takes a reason, which the client gets as `RemoteWorld.Rejected` with the close code `Kicked`. The player leaves the world and is saved at once. The connection stays for up to a second, so that the reason and the messages before it arrive.

The first field of the session hello mixes the protocol version of the game with `SessionMessages.EngineWireVersion`. The engine raises its number when an older peer would misread a message, so client and server must come from engine versions with the same number. A game raises only its own `ProtocolVersion`.

The content hash holds the ids, keys and flags of the materials, the block states and the height range of the world. `GameServer` and `RemoteWorld` add these to the `ContentHash` of their options, so a game puts there only what the engine does not know, such as recipes or the numbers of its terrain.

## Replication

- **Chunks.** `ChunkStreamer` sends the chunks around a player, nearest first, within a byte budget per tick. It sends a chunk again when it changed and tells the client to unload distant ones. The server streams one ring more than `GameServerOptions.ViewRadiusChunks`, because a client draws a chunk only when its neighbours are there; so give the same number to `RemoteWorldOptions.ViewRadius`. The bytes of a chunk are those of the save file. A chunk without edits is announced in a short message, so the client knows that it is there; a chunk whose region is still loading waits. Each message has a number, because the channel does not keep the order, and `ChunkReceiver` ignores what a newer message overtook. The first chunk goes out when the client confirmed the welcome, because the client needs the seed from it.
- **Entities.** `EntityReplicator` sends each client one snapshot per tick with what that client has not confirmed. A client changes only by what a snapshot says: what it does not name stays, and an entity goes only by a record that says so. The client confirms the newest snapshot it applied and which of the 32 before it, and ignores one that is not newer. Players are sent by themselves; the game adds entities of its own with `GameServerContext.Replicate`, or all with a component with `ReplicateAll<T>`. A client sees the nearest 32 entities within 128 m, or up to 256 with `GameServerOptions.NearestK` and `InterestRadius`. An entity that does not change costs nothing after the client confirmed it. `EntityMirror` rebuilds them on the client.
- **Size of a snapshot.** It fits one datagram, about 1100 bytes. The own entity comes first, then those that go, then the others, the longest waiting first. An entity that has waited 20 snapshots because it does not fit beside the own one goes ahead of it, in at most one snapshot of 8. What is probably still on its way is repeated only in space that is left, and entities new to the client leave half of the datagram to those that change. The components of one entity go together; only an entity that no longer fits one datagram arrives in parts. A snapshot says whether it holds all of the own entity that the client has not confirmed, and only then the client takes the number of the last used input from it. A new entity that does not fit a datagram, and a component that none can hold, are not sent. An own entity that is not sent confirms no input; a single component that is not sent does not hold up the input number, so the client then predicts without it. The server logs these, and an own entity that does not fit, because its input number may stop, and counts them in `GameServer.OversizedEntities`. Keep the components of a player well below 1 KB.
- **Intents.** What happens once, such as a click or a chat line. What was sent arrives, and in order (`ClientSession.SendIntent`, `GameServerContext.OnIntent`). The server takes 16 per tick and player (`GameServerOptions.IntentsPerTick`) and keeps up to 256. It tells with each snapshot how many it took, and `SendIntent` returns false instead of sending more than fit. A client that sends more all the same is disconnected.
- **Messages.** The way back: what the server tells one player, such as a chat line or data that is no component (`GameServerContext.Send`, `RemoteWorld.MessageArrived`). They arrive, and in order. A message has at most `NetConfig.MaxMessageSize` less two bytes, and `Send` returns false while about 250 of them, or two of the largest size, are on the way. `GameServerContext.PlayerJoined` is the first moment to send one.
- **Inputs.** What a player holds down, one for each tick (`ClientSession.SendInput`, `GameServerContext.OnInput`). They have a way of their own, because one lost packet would hold up all intents behind it.

## Inputs and prediction

The client gives each of its steps a number and sends its input, 1 to 64 bytes, on the unreliable channel. A packet repeats up to seven inputs before it, so a lost packet costs nothing. `InputQueue` on the server gives exactly one input per tick and player, whatever the client sends:

- When the input of a tick is missing, the last one is repeated and uses up the number. The real one is dropped if it still comes. So both sides count the same steps, and an input that did not change is repeated without an error.
- After 1/6 s without a real input the player stands, the handler gets an empty input, and no number is used up. When inputs come again, the queue starts with the newest two.
- More than 1/4 s of waiting inputs are cut. That happens after the server stood still, not in normal play.
- Packets with a wrong count or length, or with numbers more than 65536 ahead, are refused as a whole.
- While the world stands (`GameServerContext.PauseWorld`), inputs are used up and move nothing. Snapshots go on, so a client that still makes steps is held in place.

Each snapshot has the number of the last used input, `EntityMirror.LastInput`, and how many wait behind it, `EntityMirror.InputsWaiting`. The first tells a client which inputs it has to apply again. By the second it sets its pace: it makes its steps up to 2 % faster or slower, so that always one or two inputs wait even in bad moments, also when the clocks of the two machines differ. A client that made no steps for longer than the repeats skips numbers (`ClientSession.SkipInputs`), because the server used them up.

`RedStrata.Client` does all this for a game: see [09](09-game-api.md#playing-on-a-server). Measured on a simulated link with 100 ms round trip and 10 ms jitter, a minute of walking with turns, stops and jumps, 60 ticks per second: no correction at 0, 5 and 10 % loss. At 20 ticks per second and 10 % loss the largest was 2 cm.

## Limits

- Levels of moving fluids are not sent. A client sees the fluid of the chunk as it was sent, so prediction in flowing water can differ from the server.
- `IRegionData` is not sent. A game puts what clients must see of it into replicated entities or messages.

## Rules

- Every decoder checks sizes before it allocates.
- Hellos are rate-limited per address.
- Malformed intents and inputs are dropped and counted.
- The server is as little trusted as a client. `RemoteWorld` limits entities and chunks, and leaves a server that sends invalid data.
- Keys never appear in logs.
