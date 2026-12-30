using System.Linq;
using Barotrauma;
using Microsoft.Xna.Framework;

namespace LootNearbyMonsters;

/// <summary>
/// Decides when the bot has to give up looting and go home.
/// </summary>
public static class SafetyMonitor
{
    public sealed record DangerReport(string Reason, bool IsUrgentAttack, Character? Threat = null);

    private const double RecentAttackSeconds = 4.0;
    private const float MinHealthLossFromAttack = 2.5f;
    private const float MaxBleeding = 5f;
    private const float MinSuitConditionInPressure = 10f;
    private const float MinSuitConditionPercent = 15f;
    private const float SwapTankBelowPercent = 20f;
    private const float MinBotOxygen = 65f;

    /// <summary>
    /// The most important danger, or null if the bot is safe.
    /// </summary>
    public static DangerReport? CheckForDanger(
        Character bot,
        Item? equippedSuit,
        float lastHealth,
        Character? recentAttacker,
        double recentAttackTime,
        bool isOutside)
    {
        var danger = CheckAttack(bot, lastHealth, recentAttacker, recentAttackTime) ?? CheckInjuries(bot);
        if (danger != null || !isOutside) return danger;

        return CheckPressure(bot, equippedSuit) ?? CheckOxygen(bot, equippedSuit) ?? CheckNearbyMonsters(bot);
    }

    private static DangerReport? CheckAttack(Character bot, float lastHealth, Character? recentAttacker, double recentAttackTime)
    {
        // Reported by the Harmony postfix on HumanAIController.OnAttacked
        if (recentAttacker is { Removed: false } && Timing.TotalTime - recentAttackTime < RecentAttackSeconds)
        {
            return AttackedBy(recentAttacker);
        }

        bool lostHealth = bot.Health < lastHealth - MinHealthLossFromAttack;
        if (lostHealth && bot.LastAttacker is { Removed: false } attacker && attacker != bot)
        {
            return AttackedBy(attacker);
        }

        return null;
    }

    private static DangerReport AttackedBy(Character attacker)
    {
        var name = MonsterLootHelper.GetMonsterDisplayName(attacker);
        return new DangerReport($"Attacked by {name}! Retreating to sub!", IsUrgentAttack: true, attacker);
    }

    private static DangerReport? CheckInjuries(Character bot)
    {
        if (bot.HealthPercentage < ModConfig.Instance.RetreatHealthThresholdPercent)
        {
            return new DangerReport($"Injured ({bot.HealthPercentage:0}% HP) - retreating to sub!", IsUrgentAttack: true);
        }
        if (bot.Bleeding > MaxBleeding)
        {
            return new DangerReport("Bleeding badly - retreating to sub!", IsUrgentAttack: true);
        }
        return null;
    }

    private static DangerReport? CheckPressure(Character bot, Item? suit)
    {
        if (bot.InPressure && (suit == null || suit.Condition <= MinSuitConditionInPressure))
        {
            return new DangerReport("Pressure danger - retreating to sub!", IsUrgentAttack: true);
        }
        if (suit != null && suit.ConditionPercentage < MinSuitConditionPercent)
        {
            return new DangerReport($"Diving suit damaged ({suit.ConditionPercentage:0}%) - retreating!", IsUrgentAttack: true);
        }
        return null;
    }

    /// <summary>
    /// Also swaps to a spare tank when the one in the suit is almost empty, so that the bot can stay out longer.
    /// </summary>
    private static DangerReport? CheckOxygen(Character bot, Item? suit)
    {
        if (suit == null) return null;

        float tankPercent = EquipmentHelper.GetOxygenTankInSuit(suit)?.ConditionPercentage ?? 0f;
        if (tankPercent < SwapTankBelowPercent && EquipmentHelper.TryAutoSwapOxygenTank(bot, suit))
        {
            BotStatusTracker.Speak(bot, "Swapped to a spare oxygen tank.");
        }

        float bestTankPercent = EquipmentHelper.GetBestAvailableOxygenPercent(bot, suit);
        if (bot.Oxygen < MinBotOxygen || bestTankPercent < ModConfig.Instance.LowOxygenThresholdPercent)
        {
            return new DangerReport($"Low on oxygen ({bestTankPercent:0}%) - coming back!", IsUrgentAttack: false);
        }
        return null;
    }

    private static DangerReport? CheckNearbyMonsters(Character bot)
    {
        var closest = Character.CharacterList
            .Where(c => IsThreat(c, bot))
            .MinBy(c => Vector2.Distance(bot.WorldPosition, c.WorldPosition));
        if (closest == null) return null;

        float distance = Vector2.Distance(bot.WorldPosition, closest.WorldPosition);
        if (distance > ModConfig.Instance.ThreatDetectionRangeDisplayUnits) return null;

        var name = MonsterLootHelper.GetMonsterDisplayName(closest);
        float meters = SubmarineHelper.DisplayToMeters(distance);
        return new DangerReport($"Hostile {name} nearby ({meters:0}m) - retreating to sub!", IsUrgentAttack: true, closest);
    }

    private static bool IsThreat(Character? character, Character bot)
    {
        if (character == null || character.Removed || character.IsDead || character == bot) return false;
        if (character.IsOnPlayerTeam || character.IsPet || character.IsIncapacitated || character.Stun > 2f) return false;
        if (HumanAIController.IsFriendly(bot, character)) return false;
        // Other humans are only a threat if they are hostile or turned into husks
        return !character.IsHuman || character.IsHostileToPlayerTeam || character.IsHusk;
    }
}
