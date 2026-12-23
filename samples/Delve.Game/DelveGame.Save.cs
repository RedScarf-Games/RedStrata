using System;
using System.IO;
using RedStrata.Core.Mathematics;
using RedStrata.Core.Serialization;
using RedStrata.Gameplay;
using RedStrata.Hosting;

namespace Delve.Game;

public sealed partial class DelveGame
{
    private const byte RecordVersion = 3;
    private const byte LegacyRecordVersion = 2;
    /// <summary>Farthest position accepted from a record, in metres.</summary>
    private const double MaxCoordinate = 1e7;
    /// <summary>Largest player record accepted before parsing.</summary>
    public const int MaxPlayerRecordBytes = 16 * 1024;

    /// <summary>
    /// Set when the stored player record could not be used and the player started anew: the file with the old record, or the folder that
    /// it moves to at the next save.
    /// </summary>
    public string? DamagedRecordCopy { get; private set; }

    private void LoadOrSpawn(string saveDir)
    {
        PlayerRecordStatus status = World.ReadPlayerRecord(PlayerId, out byte[]? data);
        switch (status)
        {
            case PlayerRecordStatus.Found when TryDecode(data!):
                return;
            case PlayerRecordStatus.Found:
                DamagedRecordCopy = KeepRecord(saveDir, data!); // the next save replaces the record
                break;
            case PlayerRecordStatus.Damaged:
                DamagedRecordCopy = Path.Combine(saveDir, "damaged"); // the engine moves the file there at the next save
                break;
            case PlayerRecordStatus.Unreadable:
                throw new WorldOpenException(WorldOpenError.Unavailable, "The player record cannot be read right now.");
        }

        if (DamagedRecordCopy is not null)
        {
            _log.Error("The player record is damaged or from another version. The player starts anew; the old record is kept in " + DamagedRecordCopy + ".");
        }

        Spawn();
    }

    private static string KeepRecord(string saveDir, byte[] data)
    {
        string copy = Path.Combine(saveDir, $"player-damaged-{XxHash64.Compute(data):x16}.bin");
        try
        {
            File.WriteAllBytes(copy, data);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new WorldOpenException(WorldOpenError.Unavailable, "The damaged player record cannot be copied.", ex);
        }

        return copy;
    }

    /// <summary>Puts the player somewhere at rest and loads the area.</summary>
    private void Place(Double3 feet, double yaw, double pitch)
    {
        if (_player is null) _player = new Player(_world, feet, Body);
        else _player.Teleport(feet);
        LeaveGround();
        _player.Yaw = yaw;
        _player.Pitch = pitch;
    }

    private void Spawn()
    {
        _spawn = _world.FindSpawn(0, 0);
        Place(_spawn, 0, 0);
        _vitals = PlayerVitals.Fresh();
        _vitals.HighestY = _spawn.Y;
        _tick = 0;
        _phase = GamePhase.Playing;
        _hasWon = false;
        Inventory.Clear();
        _cursor = default;
        _selected = 0;
        Furnaces.Clear();
    }

    /// <summary>Before every save of the world, so that after a crash both are from the same moment.</summary>
    private void StagePlayer() => World.StagePlayerRecord(PlayerId, EncodePlayerRecord());

    /// <summary>Encodes the player record (v3: vitals, clock, inventory, furnaces, cursor stack, hasWon, selected slot, CRC-32C; v2 lacks the last three).</summary>
    public byte[] EncodePlayerRecord()
    {
        using var w = new ByteWriter(2048);
        w.WriteU8(RecordVersion);
        w.WriteF64(_player.Feet.X);
        w.WriteF64(_player.Feet.Y);
        w.WriteF64(_player.Feet.Z);
        w.WriteF64(_player.Yaw);
        w.WriteF64(_player.Pitch);
        w.WriteF64(_vitals.Health);
        w.WriteF64(_vitals.Hunger);
        w.WriteF64(_vitals.Saturation);
        w.WriteF64(_vitals.Air);
        w.WriteI64(_tick);
        w.WriteU8((byte)_phase);
        w.WriteI32((int)Math.Floor(_spawn.X));
        w.WriteI32((int)Math.Floor(_spawn.Y));
        w.WriteI32((int)Math.Floor(_spawn.Z));
        w.WriteU8((byte)Inventory.Size);
        for (int i = 0; i < Inventory.Size; i++)
        {
            ItemStack s = Inventory[i];
            if (s.IsEmpty)
            {
                w.WriteU16(0);
                w.WriteU8(0);
                w.WriteU16(0);
                continue;
            }
            w.WriteU16(s.Item.Value);
            w.WriteU8((byte)Math.Clamp(s.Count, 0, 255));
            w.WriteU16((ushort)Math.Clamp(s.Durability < 0 ? 0 : s.Durability, 0, ushort.MaxValue));
        }
        Furnaces.Write(w);
        ItemStack cur = _cursor;
        if (cur.IsEmpty)
        {
            w.WriteU16(0);
            w.WriteU8(0);
            w.WriteU16(0);
        }
        else
        {
            w.WriteU16(cur.Item.Value);
            w.WriteU8((byte)Math.Clamp(cur.Count, 0, 255));
            w.WriteU16((ushort)Math.Clamp(cur.Durability < 0 ? 0 : cur.Durability, 0, ushort.MaxValue));
        }
        w.WriteU8(_hasWon ? (byte)1 : (byte)0);
        w.WriteU8((byte)_selected);
        w.WriteU32(Crc32C.Compute(w.WrittenSpan));
        return w.ToArray();
    }

    /// <summary>Applies an encoded player record. Returns false and keeps a fresh or unchanged state when it is invalid.</summary>
    public bool TryLoadPlayerRecord(byte[] data) => TryDecode(data);

    private bool TryDecode(byte[] data)
    {
        if (data.Length < 6 || data.Length > MaxPlayerRecordBytes || (data[0] != RecordVersion && data[0] != LegacyRecordVersion)) return false;
        bool v3 = data[0] == RecordVersion;
        ReadOnlySpan<byte> body = data.AsSpan(0, data.Length - 4);
        uint crc = BitConverter.ToUInt32(data, data.Length - 4);
        if (!BitConverter.IsLittleEndian) crc = System.Buffers.Binary.BinaryPrimitives.ReverseEndianness(crc);
        if (Crc32C.Compute(body) != crc) return false;
        try
        {
            var r = new ByteReader(body);
            r.ReadU8();
            double x = r.ReadF64(), y = r.ReadF64(), z = r.ReadF64();
            double yaw = r.ReadF64(), pitch = r.ReadF64();
            double health = r.ReadF64(), hunger = r.ReadF64(), sat = r.ReadF64(), air = r.ReadF64();
            long tick = r.ReadI64();
            byte phase = r.ReadU8();
            var spawn = new Double3(r.ReadI32() + 0.5, r.ReadI32(), r.ReadI32() + 0.5);
            int slotCount = r.ReadU8();
            if (slotCount != Inventory.Size || phase > (byte)GamePhase.Won || tick < 0) return false;
            if (!(Math.Abs(x) <= MaxCoordinate && Math.Abs(y) <= MaxCoordinate && Math.Abs(z) <= MaxCoordinate)
                || !(Math.Abs(spawn.X) <= MaxCoordinate && Math.Abs(spawn.Y) <= MaxCoordinate && Math.Abs(spawn.Z) <= MaxCoordinate)
                || !double.IsFinite(yaw) || !double.IsFinite(pitch) || !double.IsFinite(health)
                || !double.IsFinite(hunger) || !double.IsFinite(sat) || !double.IsFinite(air)) return false;
            var slots = new ItemStack[slotCount];
            for (int i = 0; i < slotCount; i++)
            {
                var id = new ItemId(r.ReadU16());
                int count = r.ReadU8();
                int dur = r.ReadU16();
                if (id.IsNone || !Content.HasItem(id) || count <= 0) continue;
                ItemDef def = Content.Item(id);
                count = Math.Min(count, def.MaxStack);
                dur = def.Kind == ItemKind.Tool ? Math.Clamp(dur, 1, def.Durability) : -1;
                slots[i] = new ItemStack(id, count, dur);
            }
            var furnaces = new FurnaceSystem(Content);
            furnaces.Read(ref r);
            ItemStack cursor = default;
            bool hasWon = phase == (byte)GamePhase.Won;
            int selected = 0;
            if (v3)
            {
                var cid = new ItemId(r.ReadU16());
                int ccount = r.ReadU8();
                int cdur = r.ReadU16();
                if (!cid.IsNone && Content.HasItem(cid) && ccount > 0)
                {
                    ItemDef cdef = Content.Item(cid);
                    cursor = new ItemStack(cid, Math.Min(ccount, cdef.MaxStack),
                        cdef.Kind == ItemKind.Tool ? Math.Clamp(cdur, 1, cdef.Durability) : -1);
                }
                hasWon |= r.ReadU8() != 0;
                selected = r.ReadU8();
                if (selected >= SlotCount) return false;
            }
            if (r.Remaining != 0) return false;

            Furnaces.CopyFrom(furnaces);
            _cursor = cursor;
            _selected = selected;

            Place(new Double3(x, y, z), yaw, pitch);
            _vitals = PlayerVitals.Fresh();
            _vitals.Health = Math.Clamp(health, 0, SurvivalRules.MaxHealth);
            _vitals.Hunger = Math.Clamp(hunger, 0, SurvivalRules.MaxHunger);
            _vitals.Saturation = Math.Clamp(sat, 0, SurvivalRules.MaxHunger);
            _vitals.Air = Math.Clamp(air, 0, SurvivalRules.MaxAir);
            _vitals.HighestY = _player.Feet.Y;
            _tick = tick;
            _phase = (GamePhase)phase;
            _hasWon = hasWon;
            _spawn = spawn;
            if (_phase != GamePhase.Dead && _vitals.Health <= 0) _vitals.Health = 1;
            Inventory.Clear();
            for (int i = 0; i < slotCount; i++) Inventory.Set(i, slots[i]);
            return true;
        }
        catch (WireFormatException)
        {
            return false;
        }
    }
}
