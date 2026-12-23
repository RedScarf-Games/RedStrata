using System;

namespace Delve.Game;

/// <summary>Mutable player vitals.</summary>
public struct PlayerVitals
{
    public double Health;
    public double Hunger;
    public double Saturation;
    public double Air;
    public double HighestY;
    public bool WasOnGround;
    public double RegenTimer;
    public double StarveTimer;
    public double DrownTimer;
    public double LavaTimer;
    public double HurtCooldown;

    /// <summary>Full health and hunger, 5 saturation, 10 air.</summary>
    public static PlayerVitals Fresh()
    {
        return new PlayerVitals { Health = 20, Hunger = 20, Saturation = 5, Air = 10, WasOnGround = true };
    }
}

/// <summary>Per-step environment of the player.</summary>
public readonly record struct VitalsInput(double FeetY, bool OnGround, bool InFluid, bool HeadInWater, bool InLava,
    bool Sprinting, bool Moving, bool Peaceful = false);

/// <summary>Hunger, regeneration, drowning, lava and fall damage.</summary>
public static class SurvivalRules
{
    public const double MaxHealth = 20;
    public const double MaxHunger = 20;
    public const double MaxAir = 10;
    /// <summary>Hunger points lost per second when idle (1 per 90 s).</summary>
    public const double BaseHungerRate = 1.0 / 90.0;
    public const double SprintHungerFactor = 3.0;
    public const double MoveHungerFactor = 1.5;
    public const double RegenInterval = 4.0;
    public const double RegenHungerThreshold = 18;
    /// <summary>Extra hunger points spent per regenerated health point.</summary>
    public const double RegenHungerCost = 0.5;
    public const double StarveInterval = 4.0;
    public const double AirRefillPerSecond = 5.0;
    public const double DrownInterval = 1.0;
    public const double DrownDamage = 2.0;
    public const double LavaInterval = 0.5;
    public const double LavaDamage = 4.0;
    public const double SafeFall = 3.0;

    /// <summary>Advances vitals by dt seconds. Outputs damage to apply; Health is only changed by regeneration.</summary>
    public static void Step(ref PlayerVitals v, in VitalsInput i, double dt, out double damage)
    {
        damage = 0;
        if (dt <= 0)
        {
            return;
        }
        if (v.HurtCooldown > 0)
        {
            v.HurtCooldown = Math.Max(0, v.HurtCooldown - dt);
        }

        // Falling.
        if (i.InFluid)
        {
            v.HighestY = i.FeetY;
        }
        else if (i.OnGround)
        {
            if (!v.WasOnGround)
            {
                damage += FallDamage(v.HighestY - i.FeetY);
            }
            v.HighestY = i.FeetY;
        }
        else
        {
            if (v.WasOnGround || i.FeetY > v.HighestY)
            {
                v.HighestY = i.FeetY;
            }
        }
        v.WasOnGround = i.OnGround;

        // Hunger.
        if (!i.Peaceful)
        {
            double rate = BaseHungerRate;
            if (i.Sprinting)
            {
                rate *= SprintHungerFactor;
            }
            else if (i.Moving)
            {
                rate *= MoveHungerFactor;
            }
            Drain(ref v, rate * dt);
        }

        // Regeneration and starvation.
        if (v.Hunger >= RegenHungerThreshold && v.Health < MaxHealth)
        {
            v.RegenTimer += dt;
            while (v.RegenTimer >= RegenInterval)
            {
                v.RegenTimer -= RegenInterval;
                if (v.Health < MaxHealth)
                {
                    v.Health = Math.Min(MaxHealth, v.Health + 1);
                    if (!i.Peaceful)
                    {
                        Drain(ref v, RegenHungerCost);
                    }
                }
            }
        }
        else
        {
            v.RegenTimer = 0;
        }
        if (v.Hunger <= 0 && !i.Peaceful)
        {
            v.StarveTimer += dt;
            while (v.StarveTimer >= StarveInterval)
            {
                v.StarveTimer -= StarveInterval;
                damage += 1;
            }
        }
        else
        {
            v.StarveTimer = 0;
        }

        // Air.
        if (i.HeadInWater)
        {
            v.Air = Math.Max(0, v.Air - dt);
            if (v.Air <= 0)
            {
                v.DrownTimer += dt;
                while (v.DrownTimer >= DrownInterval)
                {
                    v.DrownTimer -= DrownInterval;
                    damage += DrownDamage;
                }
            }
        }
        else
        {
            v.Air = Math.Min(MaxAir, v.Air + AirRefillPerSecond * dt);
            v.DrownTimer = 0;
        }

        // Lava.
        if (i.InLava)
        {
            v.LavaTimer += dt;
            while (v.LavaTimer >= LavaInterval)
            {
                v.LavaTimer -= LavaInterval;
                damage += LavaDamage;
            }
        }
        else
        {
            v.LavaTimer = 0;
        }
    }

    /// <summary>Damage from falling the given distance: max(0, floor(distance - 3)).</summary>
    public static double FallDamage(double fallDistance)
    {
        return Math.Max(0, Math.Floor(fallDistance - SafeFall));
    }

    /// <summary>Subtracts damage. Returns true when the player died.</summary>
    public static bool ApplyDamage(ref PlayerVitals v, double amount)
    {
        if (amount > 0)
        {
            v.Health -= amount;
            v.HurtCooldown = 0.5;
        }
        return v.Health <= 0;
    }

    /// <summary>Eats a food item. False when hunger is full or the item is not food.</summary>
    public static bool Eat(ref PlayerVitals v, ItemDef food)
    {
        if (food.Kind != ItemKind.Food || food.Food <= 0 || v.Hunger >= MaxHunger)
        {
            return false;
        }
        v.Hunger = Math.Min(MaxHunger, v.Hunger + food.Food);
        v.Saturation = Math.Min(v.Hunger, v.Saturation + food.Saturation);
        return true;
    }

    private static void Drain(ref PlayerVitals v, double amount)
    {
        if (v.Saturation > 0)
        {
            double used = Math.Min(v.Saturation, amount);
            v.Saturation -= used;
            amount -= used;
        }
        v.Hunger = Math.Max(0, v.Hunger - amount);
    }
}
