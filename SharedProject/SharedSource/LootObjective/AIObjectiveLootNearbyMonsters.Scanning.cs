using System.Collections.Generic;
using System.Linq;
using Barotrauma;
using Microsoft.Xna.Framework;

namespace LootNearbyMonsters;

// Scanning: choose the next target, or go home if there is none.
public sealed partial class AIObjectiveLootNearbyMonsters
{
    private List<Entity> FindTargets(Submarine? mainSub)
    {
        float range = ModConfig.Instance.LootRangeMeters;
        if (!LootsWrecks) return MonsterLootHelper.FindLootTargetsInRange(mainSub, range, _ignoredTargets, character);

        var wrecks = SubmarineHelper.FindWrecksInRange(mainSub, range).Where(w => !_ignoredWrecks.Contains(w)).ToList();
        return MonsterLootHelper.FindWreckLoot(wrecks, _ignoredTargets, character);
    }

    private void UpdateScanning(Submarine? mainSub)
    {
        var targets = FindTargets(mainSub);
        BotStatusTracker.GetOrCreate(character).MonstersRemaining = targets.Count;

        if (targets.Count == 0)
        {
            bool hasDoneNothingYet = !_equipmentReady && !_hasEquippedGear && _lootedItems.Count == 0 && Stowed.Count == 0;
            if (hasDoneNothingYet)
            {
                FinishAndDismiss(DescribeNothingFound(mainSub));
            }
            else
            {
                FinishLooting(mainSub);
            }
            return;
        }

        if (!InventoryHelper.HasRoomForLoot(character))
        {
            _returningBecauseInventoryFull = true;
            SetState(BotLootState.Returning);
            ReportStatus("Inventory full! Returning to sub to drop off loot.", speak: true);
            return;
        }

        if (!_equipmentReady && NeedsDivingGear(targets, mainSub))
        {
            _hasEquippedGear = true;
            SetGearStep(GearStep.StowBelongings);
            SetState(BotLootState.Preparing);
            ReportStatus($"Found {targets.Count} thing(s) to loot. Preparing equipment.", speak: true);
            return;
        }

        HeadForNearest(targets);
    }

    /// <summary>
    /// Only if there is a target outside, or if the bot isn't safe without a suit where it is.
    /// </summary>
    private bool NeedsDivingGear(List<Entity> targets, Submarine? mainSub)
    {
        return targets.Any(t => !SubmarineHelper.IsInsideFriendlySub(t, mainSub)) || !StorageHelper.IsSafeToRemoveSuit(character);
    }

    private void HeadForNearest(List<Entity> targets)
    {
        var nearest = targets.MinBy(t => Vector2.DistanceSquared(character.WorldPosition, t.WorldPosition))!;
        _currentTarget = nearest;
        _targetElapsedTimer = 0f;
        ResetProgressTracking();

        SetState(BotLootState.MovingToTarget);
        ReportStatus($"Heading to loot {MonsterLootHelper.GetTargetDisplayName(nearest)} ({GetDistanceMeters(nearest):0}m)");
    }

    private string DescribeNothingFound(Submarine? mainSub)
    {
        float range = ModConfig.Instance.LootRangeMeters;
        if (!LootsWrecks) return $"No dead monsters with loot or loose items found within {range:0}m.";

        var wrecks = SubmarineHelper.FindWrecksInRange(mainSub, range);
        if (wrecks.Count == 0) return $"No wreck found within {range:0}m.";
        return wrecks.Any(SubmarineHelper.IsThalamusAlive)
            ? "I'm not going in there: there is a living thalamus in the wreck."
            : "There is nothing left to loot in the wreck.";
    }

    /// <summary>
    /// Nothing left to loot: go home, or straight to storing when already there. The result of the last target is said in
    /// the same message, because a second one right after it would be skipped.
    /// </summary>
    private void FinishLooting(Submarine? mainSub, string lastResult = "")
    {
        _returningBecauseInventoryFull = false;
        string done = _ignoredTargets.Count > 0 || _ignoredWrecks.Count > 0
            ? "Nothing else I can loot!"
            : "Everything in range looted!";
        if (lastResult != "") done = $"{lastResult} {done}";

        bool isHome = character.CurrentHull != null && (mainSub == null || character.CurrentHull.Submarine == mainSub);
        if (isHome)
        {
            StartStoring();
            BotStatusTracker.SpeakResult(character, $"{done} Storing gear and loot.");
        }
        else
        {
            SetState(BotLootState.Returning);
            BotStatusTracker.SpeakResult(character, $"{done} Returning to sub.");
        }
    }
}
