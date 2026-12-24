using System;
using System.Collections.Generic;
using System.Linq;
using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;

namespace LootNearbyMonsters;

public static class SafetyMonitor
{
    public sealed record DangerReport(bool InDanger, string Reason, bool IsUrgentAttack);

    public static DangerReport CheckForDanger(
        Character bot,
        Item? equippedSuit,
        float lastHealth,
        Character? recentAttacker,
        double recentAttackTime,
        bool isOutside)
    {
        var cfg = ModConfig.Instance;

        // 1. Recent hostile attack (from Harmony postfix on HumanAIController.OnAttacked or LastDamageTime)
        var now = Timing.TotalTime;
        if (recentAttacker != null && !recentAttacker.Removed && (now - recentAttackTime) < 4.0)
        {
            var name = MonsterLootHelper.GetMonsterDisplayName(recentAttacker);
            return new DangerReport(true, $"Attacked by {name}! Retreating to sub!", IsUrgentAttack: true);
        }

        if (bot.Health < lastHealth - 2.5f && bot.LastAttacker != null && !bot.LastAttacker.Removed && bot.LastAttacker != bot)
        {
            var name = MonsterLootHelper.GetMonsterDisplayName(bot.LastAttacker);
            return new DangerReport(true, $"Attacked by {name}! Retreating to sub!", IsUrgentAttack: true);
        }

        // 2. Significant health loss / bleeding
        if (bot.HealthPercentage < cfg.RetreatHealthThresholdPercent)
        {
            return new DangerReport(true, $"Injured ({bot.HealthPercentage:0}% HP) - retreating to sub!", IsUrgentAttack: true);
        }

        if (bot.Bleeding > 5f)
        {
            return new DangerReport(true, "Bleeding badly - retreating to sub!", IsUrgentAttack: true);
        }

        // 3. Pressure danger / damaged diving suit while outside
        if (isOutside)
        {
            if (bot.InPressure && (equippedSuit == null || equippedSuit.Condition <= 10f))
            {
                return new DangerReport(true, "Pressure danger - retreating to sub!", IsUrgentAttack: true);
            }

            if (equippedSuit != null && equippedSuit.ConditionPercentage < 15f)
            {
                return new DangerReport(true, $"Diving suit damaged ({equippedSuit.ConditionPercentage:0}%) - retreating!", IsUrgentAttack: true);
            }
        }

        // 4. Low oxygen check (auto-swap spare tank if possible before retreating!)
        if (isOutside && equippedSuit != null)
        {
            var currentTank = EquipmentHelper.GetOxygenTankInSuit(equippedSuit);
            float currentTankPct = currentTank?.ConditionPercentage ?? 0f;

            if (currentTankPct < 20f)
            {
                if (EquipmentHelper.TryAutoSwapOxygenTank(bot, equippedSuit))
                {
                    BotStatusTracker.ForceSpeak(bot, "Swapped to a spare oxygen tank.");
                }
            }

            float bestO2 = EquipmentHelper.GetBestAvailableOxygenPercent(bot, equippedSuit);
            if (bot.Oxygen < 65f || bestO2 < cfg.LowOxygenThresholdPercent)
            {
                return new DangerReport(true, $"Low on oxygen ({bestO2:0}%) - coming back!", IsUrgentAttack: false);
            }
        }

        // 5. Nearby live hostile monster threat
        if (isOutside)
        {
            float threatDisplayDist = cfg.ThreatDetectionRangeDisplayUnits;
            Character? closestThreat = null;
            float closestDist = float.MaxValue;

            foreach (var c in Character.CharacterList)
            {
                if (c == null || c.Removed || c.IsDead || c == bot) continue;
                if (c.IsOnPlayerTeam || c.IsPet || c.IsIncapacitated || c.Stun > 2f) continue;
                if (HumanAIController.IsFriendly(bot, c)) continue;
                if (c.IsHuman && !c.IsHostileToPlayerTeam && !c.IsHusk) continue;

                float dist = Vector2.Distance(bot.WorldPosition, c.WorldPosition);
                if (dist <= threatDisplayDist && dist < closestDist)
                {
                    closestDist = dist;
                    closestThreat = c;
                }
            }

            if (closestThreat != null)
            {
                float distMeters = MonsterLootHelper.DisplayToMeters(closestDist);
                var name = MonsterLootHelper.GetMonsterDisplayName(closestThreat);
                return new DangerReport(true, $"Hostile {name} nearby ({distMeters:0}m) - retreating to sub!", IsUrgentAttack: true);
            }
        }

        return new DangerReport(false, string.Empty, false);
    }
}
