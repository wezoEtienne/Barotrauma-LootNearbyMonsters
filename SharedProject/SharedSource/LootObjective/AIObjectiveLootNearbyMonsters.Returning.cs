using System;
using System.Linq;
using Barotrauma;
using Microsoft.Xna.Framework;

namespace LootNearbyMonsters;

// Returning and retreating: go back to the sub, out of a wreck and around monsters if needed.
public sealed partial class AIObjectiveLootNearbyMonsters
{
    private const float ThreatDetourMinDistanceFromSubMeters = 8f;

    private void BeginRetreat(SafetyMonitor.DangerReport danger)
    {
        _retreatReason = danger.Reason;
        _returningDueToDanger = true;
        _returningBecauseInventoryFull = false;
        _currentTarget = null;
        SetState(BotLootState.Retreating);
        _retreatThreat = danger.Threat;
        ReportStatus(danger.Reason, speak: true, urgent: danger.IsUrgentAttack);
    }

    private void UpdateReturning(float deltaTime, Submarine? mainSub)
    {
        if (mainSub == null)
        {
            FinishAndDismiss("Cannot locate submarine.");
            return;
        }

        bool isRetreat = _state == BotLootState.Retreating;
        if (SubmarineHelper.IsInsideFriendlySub(character, mainSub))
        {
            ArriveInSub(isRetreat);
            return;
        }

        if (IsLeavingWreck(mainSub, isRetreat)) return;

        UpdateReturnHull(mainSub);
        if (_returnHull == null) return;

        string action = isRetreat ? _retreatReason : "Returning to sub";
        string distance = $"{GetDistanceMeters(_returnHull):0}m{(isRetreat ? " to sub" : "")}";
        ReportStatus($"{action} ({distance})");

        // Target a hull rather than a waypoint: only entities with an AITarget make HumanAIController path around the sub.
        EnsureGoTo(_returnHull, allowOutside: true);

        if (isRetreat && character.CurrentHull == null && IsFarFromSub(mainSub))
        {
            SteerAwayFromThreat(deltaTime, _returnHull.WorldPosition);
        }
    }

    private void ArriveInSub(bool isRetreat)
    {
        ClearGoTo();
        EquipmentHelper.UnequipScooter(character);
        StartStoring();

        string message;
        if (isRetreat)
        {
            message = $"Back safely inside sub ({_retreatReason}). Storing items.";
        }
        else if (_returningBecauseInventoryFull)
        {
            message = "Back inside sub. Dropping off loot before continuing.";
        }
        else
        {
            message = "Back inside sub. Storing equipment and loot.";
        }
        ReportStatus(message, speak: true);
    }

    /// <summary>
    /// Get out of the wreck first: its waypoints aren't linked to those of the sub.
    /// Returns false if the bot is outside already, or if there is no exit to head for.
    /// </summary>
    private bool IsLeavingWreck(Submarine mainSub, bool isRetreat)
    {
        if (character.CurrentHull?.Submarine is not { } wreck)
        {
            if (_outboundWaypoint != null)
            {
                _outboundWaypoint = null;
                ClearGoTo();
            }
            return false;
        }

        bool exitFailed = _goTo != null && _goTo.Target == _outboundWaypoint && (_goTo.Abandon || _goTo.IsCompleted);
        if (exitFailed)
        {
            if (_outboundWaypoint != null) _failedOutboundWaypoints.Add(_outboundWaypoint);
            _outboundWaypoint = null;
            ClearGoTo();
        }

        _outboundWaypoint ??= FindOutboundWaypoint(wreck, mainSub.WorldPosition);
        if (_outboundWaypoint == null)
        {
            // All exits failed once: try them again
            _failedOutboundWaypoints.Clear();
            return false;
        }

        ReportStatus(isRetreat ? $"{_retreatReason} (leaving the wreck)" : "Leaving the wreck");
        EnsureGoTo(_outboundWaypoint, allowOutside: true);
        return true;
    }

    // ------------------------------------------------------------------
    // CHOOSING WHERE TO ENTER THE SUB
    // ------------------------------------------------------------------
    private void UpdateReturnHull(Submarine mainSub)
    {
        if (_goTo?.Abandon == true && _returnHull != null)
        {
            _failedReturnHulls.Add(_returnHull);
            _returnHull = null;
        }
        if (_returnHull == null || _returnHull.Removed)
        {
            _returnHull = FindReturnHull(mainSub);
        }
        if (_returnHull == null)
        {
            // Everything failed once: start over, the situation may have changed (doors, currents, moving sub)
            _failedReturnHulls.Clear();
        }
    }

    /// <summary>
    /// The hull the bot left the sub through is known to be reachable, so prefer that one; otherwise the closest.
    /// </summary>
    private Hull? FindReturnHull(Submarine mainSub)
    {
        var candidates = mainSub.GetHulls(alsoFromConnectedSubs: true).Where(h => !h.Removed && !_failedReturnHulls.Contains(h)).ToList();
        if (_lastSubHull != null && candidates.Contains(_lastSubHull)) return _lastSubHull;
        return candidates.MinBy(h => Vector2.DistanceSquared(character.WorldPosition, h.WorldPosition));
    }

    // ------------------------------------------------------------------
    // AVOIDING THE THREAT
    // ------------------------------------------------------------------
    private bool IsFarFromSub(Submarine mainSub)
    {
        float distance = SubmarineHelper.GetDistanceFromSubDisplay(character.WorldPosition, mainSub);
        return SubmarineHelper.DisplayToMeters(distance) > ThreatDetourMinDistanceFromSubMeters;
    }

    /// <summary>
    /// The game's pathing ignores monsters: bend the route sideways while the threat is close to the way home.
    /// </summary>
    private void SteerAwayFromThreat(float deltaTime, Vector2 homeWorldPos)
    {
        if (_retreatThreat == null || _retreatThreat.Removed || _retreatThreat.IsDead) return;

        Vector2 route = homeWorldPos - character.WorldPosition;
        float distance = route.Length();
        if (distance < 1f) return;
        route /= distance;

        Vector2 toThreat = _retreatThreat.WorldPosition - character.WorldPosition;
        float ahead = Vector2.Dot(toThreat, route);
        if (ahead <= 0f || ahead > distance) return;

        Vector2 lateral = new(-route.Y, route.X);
        float offset = Vector2.Dot(toThreat, lateral);
        if (Math.Abs(offset) > ModConfig.Instance.ThreatDetectionRangeDisplayUnits) return;
        if (offset > 0f) lateral = -lateral;

        // Match the strength of the steering that AIObjectiveGoTo has just applied, giving a course of about 45 degrees
        bool usingScooter = EquipmentHelper.IsHoldingScooter(character);
        if (usingScooter)
        {
            // The scooter pulls towards the cursor
            character.CursorPosition += lateral * Vector2.Distance(character.CursorPosition, character.Position);
        }
        SteeringManager.SteeringManual(deltaTime, lateral * (usingScooter || SteeringManager == PathSteering ? 1f : 10f));
    }
}
