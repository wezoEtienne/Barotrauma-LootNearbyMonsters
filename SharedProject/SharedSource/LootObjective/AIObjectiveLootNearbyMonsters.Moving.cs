using Barotrauma;
using Microsoft.Xna.Framework;

namespace LootNearbyMonsters;

// Moving: travel to the current target, through airlocks, caves and wrecks, and skip it if it can't be reached.
public sealed partial class AIObjectiveLootNearbyMonsters
{
    private const float LootDistanceDisplay = 140f;
    private const float MaxOutsideTravelSeconds = 120f;
    private const float MaxWreckTravelSeconds = 300f;
    private const int MaxTravelFailures = 4;
    private const int MaxFailuresPerWreck = 4;

    private void UpdateMovingToTarget(float deltaTime, Submarine? mainSub)
    {
        var target = _currentTarget;
        if (target == null || target.Removed || !MonsterLootHelper.IsLootTarget(target, character, LootsWrecks))
        {
            _currentTarget = null;
            SetState(BotLootState.Scanning);
            return;
        }

        bool targetInsideSub = SubmarineHelper.IsInsideFriendlySub(target, mainSub);
        bool botInsideSub = SubmarineHelper.IsInsideFriendlySub(character, mainSub);
        string targetName = MonsterLootHelper.GetTargetDisplayName(target);

        UpdateTravelTimer(deltaTime, targetInsideSub, botInsideSub);

        if (IsWithinReach(target, targetInsideSub, botInsideSub))
        {
            ClearGoTo();
            _lootTimer = 0f;
            SetState(BotLootState.Looting);
            ReportStatus($"Looting {targetName}...");
            return;
        }

        if (ShouldGiveUp(deltaTime, target, targetInsideSub, botInsideSub))
        {
            SkipUnreachableTarget(target, targetName);
            return;
        }

        string action = botInsideSub && !targetInsideSub ? "Exiting sub via airlock to loot" : "Heading to loot";
        ReportStatus($"{action} {targetName} ({GetDistanceMeters(target):0}m)");

        TravelToTarget(target, targetInsideSub, botInsideSub);
    }

    /// <summary>
    /// For a target outside, the time only counts once the bot has left the sub: it may have to wait for the airlock.
    /// </summary>
    private void UpdateTravelTimer(float deltaTime, bool targetInsideSub, bool botInsideSub)
    {
        if (targetInsideSub)
        {
            _targetElapsedTimer += deltaTime;
            return;
        }
        if (botInsideSub) return;

        if (!_targetOutsideTravelStarted)
        {
            _targetElapsedTimer = 0f;
            _targetOutsideTravelStarted = true;
        }
        _targetElapsedTimer += deltaTime;
    }

    private bool IsWithinReach(Entity target, bool targetInsideSub, bool botInsideSub)
    {
        bool isClose = Vector2.Distance(character.WorldPosition, target.WorldPosition) <= LootDistanceDisplay &&
                       (!botInsideSub || targetInsideSub);
        if (!SubmarineHelper.IsWreck(target.Submarine)) return isClose;

        // Not through walls and floors: be in the same room, or let the game decide that it can be interacted with
        if (character.CurrentHull?.Submarine != target.Submarine) return false;
        var targetHull = (target as Character)?.CurrentHull ?? (target as Item)?.CurrentHull;
        bool isInSameRoom = character.CurrentHull == targetHull;
        bool hasArrived = _goTo is { IsCompleted: true } && _goTo.Target == target;
        return (isClose && isInSameRoom) || hasArrived;
    }

    // ------------------------------------------------------------------
    // GIVING UP
    // ------------------------------------------------------------------

    /// <summary>
    /// If the bot is stuck, if it takes unreasonably long, or if there is no path.
    /// </summary>
    private bool ShouldGiveUp(float deltaTime, Entity target, bool targetInsideSub, bool botInsideSub)
    {
        bool isStuck = false;
        if (botInsideSub)
        {
            // Inside, the bot may have to wait for doors and airlocks
            ResetProgressTracking();
        }
        else
        {
            isStuck = IsStuck(deltaTime);
        }

        float maxSeconds = SubmarineHelper.IsWreck(target.Submarine) ? MaxWreckTravelSeconds : MaxOutsideTravelSeconds;
        bool isTimeUp = (targetInsideSub || _targetOutsideTravelStarted) && _targetElapsedTimer > maxSeconds;
        return isStuck || isTimeUp || _travelFailures >= MaxTravelFailures;
    }

    private void SkipUnreachableTarget(Entity target, string targetName)
    {
        _ignoredTargets.Add(target);
        if (LootsWrecks && target.Submarine != null && ++_wreckFailures >= MaxFailuresPerWreck)
        {
            // Probably all behind the same blocked door
            _wreckFailures = 0;
            _ignoredWrecks.Add(target.Submarine);
            BotStatusTracker.SpeakResult(character, "I can't get to the rest of the loot in this wreck.");
        }
        else
        {
            BotStatusTracker.Speak(character, $"Cannot reach {targetName}, skipping to the next target.");
        }
        _currentTarget = null;
        SetState(BotLootState.Scanning);
    }

    // ------------------------------------------------------------------
    // CHOOSING THE WAY
    // ------------------------------------------------------------------

    /// <summary>
    /// Leaves the current sub or wreck on the side of the target first, then heads for the target itself.
    /// </summary>
    private void TravelToTarget(Entity target, bool targetInsideSub, bool botInsideSub)
    {
        // Going from one sub or wreck to another, or outside, means leaving the current one first
        var botSub = character.CurrentHull?.Submarine;
        bool mustExit = botSub != null && (target.Submarine == null || !botSub.GetConnectedSubs().Contains(target.Submarine));

        HandleEndedGoTo(mustExit);

        if (_outboundWaypoint?.Removed == true || (!mustExit && (targetInsideSub || botSub != null)))
        {
            _outboundWaypoint = null;
        }
        else if (mustExit)
        {
            _outboundWaypoint ??= FindOutboundWaypoint(botSub!, target.WorldPosition);
        }

        EnsureGoTo((ISpatialEntity?)_outboundWaypoint ?? target, allowOutside: !botInsideSub || !targetInsideSub);
        if (_outboundWaypoint == null && SubmarineHelper.IsWreck(target.Submarine)) SelectWreckTarget(target);
    }

    private void HandleEndedGoTo(bool mustExit)
    {
        if (_goTo == null || (!_goTo.Abandon && !_goTo.IsCompleted)) return;

        // Reaching the exit waypoint while still inside means it doesn't actually lead outside
        bool failed = _goTo.Abandon || (_outboundWaypoint != null && mustExit);
        if (failed)
        {
            _travelFailures++;
            if (_outboundWaypoint != null) _failedOutboundWaypoints.Add(_outboundWaypoint);
        }
        _outboundWaypoint = null;
        ClearGoTo();
    }

    /// <summary>
    /// Outside, HumanAIController only looks for a way into a sub when the selected AI target is in it. Nothing in a wreck
    /// has one (hulls in other subs do), so provide it after the go-to has selected its own. It is kept out of the
    /// list of AI targets, so that monsters don't react to it.
    /// </summary>
    private void SelectWreckTarget(Entity target)
    {
        if (target.AiTarget != null) return;
        if (_wreckAiTarget?.Entity != target)
        {
            _wreckAiTarget = new AITarget(target);
            AITarget.List.Remove(_wreckAiTarget);
        }
        HumanAIController.SelectTarget(_wreckAiTarget);
    }
}
