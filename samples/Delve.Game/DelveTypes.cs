using RedStrata.Core.Mathematics;
using RedStrata.World;

namespace Delve.Game;

/// <summary>
/// One frame of player input. Yaw 0 faces +Z; pitch is positive upward, clamped to ±89°. <c>MoveX</c> (right) and <c>MoveY</c> (ahead) are the
/// position of a stick, -1 to 1; unless both are 0 they are used in place of the four direction keys.
/// </summary>
public readonly record struct PlayerInput(double Yaw, double Pitch, bool Forward, bool Back, bool Left, bool Right, bool Jump, bool Sprint,
    bool Attack = false, bool Use = false, bool Sneak = false, double MoveX = 0, double MoveY = 0)
{
    internal bool UsesStick => MoveX != 0 || MoveY != 0;
}

/// <summary>An inventory slot: material and count (Air with count 0 when empty).</summary>
public readonly record struct SlotStack(MaterialId Material, int Count);

/// <summary>Read-only snapshot of the player.</summary>
public readonly record struct PlayerView(
    Double3 Eye,
    Double3 Feet,
    double Yaw,
    double Pitch,
    bool OnGround,
    bool InFluid,
    int Crystals,
    int CrystalGoal,
    SlotStack[] Slots,
    int SelectedSlot,
    bool Won,
    double Health = 0,
    double MaxHealth = 20,
    double Hunger = 0,
    double MaxHunger = 20,
    double Air = 10,
    bool HeadInWater = false,
    bool InLava = false,
    GamePhase Phase = GamePhase.Playing,
    double DigProgress = 0,
    double HurtFlash = 0);

/// <summary>Block the player is looking at, within reach.</summary>
public readonly record struct TargetInfo(Int3 Cell, Int3 Normal, bool Valid);

/// <summary>Render snapshot of a mob.</summary>
public readonly record struct MobView(int Id, MobKind Kind, Double3 Feet, double Yaw, double WalkPhase, double HurtFlash, byte Light);

/// <summary>Render snapshot of a dropped item.</summary>
public readonly record struct DropView(int Id, ItemId Item, Double3 Position, double Spin, byte Light);

/// <summary>Snapshot of an open furnace.</summary>
public readonly record struct FurnaceView(Int3 Cell, ItemStack Input, ItemStack Fuel, ItemStack Output, double Burn01, double Progress01);

/// <summary>
/// World clock. Tick 0 is morning: TimeOfDay = ((Tick + TicksPerDay/4) mod TicksPerDay) / TicksPerDay. TimeOfDay is in [0,1): 0.25..0.70 full day, 0.70..0.80 dusk ramp, 0.80..1.15 (wrapping) night, 0.15..0.25 dawn ramp.
/// </summary>
public readonly record struct GameClock(long Tick)
{
    /// <summary>Ticks in one day.</summary>
    public const int TicksPerDay = 72000;

    /// <summary>Tick 0 starts at TimeOfDay 0.25 (morning, full daylight).</summary>
    public const int StartOffsetTicks = TicksPerDay / 4;

    /// <summary>Fraction of the day in [0,1).</summary>
    public double TimeOfDay
    {
        get
        {
            long m = (Tick + StartOffsetTicks) % TicksPerDay;
            if (m < 0)
            {
                m += TicksPerDay;
            }
            return (double)m / TicksPerDay;
        }
    }

    /// <summary>Day number (floor division; negative ticks give negative days).</summary>
    public long Day
    {
        get
        {
            long d = Tick / TicksPerDay;
            return Tick % TicksPerDay < 0 ? d - 1 : d;
        }
    }

    /// <summary>Daylight in [0.15, 1]: 1 from 0.25 to 0.70, 0.15 from 0.80 to 0.15 (wrapping), linear ramps between.</summary>
    public double Daylight
    {
        get
        {
            double t = TimeOfDay;
            if (t >= 0.25 && t <= 0.70)
            {
                return 1.0;
            }
            if (t > 0.70 && t < 0.80)
            {
                return 1.0 - (t - 0.70) / 0.10 * 0.85;
            }
            if (t >= 0.15 && t < 0.25)
            {
                return 0.15 + (t - 0.15) / 0.10 * 0.85;
            }
            return 0.15;
        }
    }
}
