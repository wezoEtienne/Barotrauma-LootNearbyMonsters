using System;
using System.Linq;
using Barotrauma;
using Microsoft.Xna.Framework;

namespace LootNearbyMonsters;

// Travel: the movement shared by the phases.
public sealed partial class AIObjectiveLootNearbyMonsters
{
    private const float PickupDistanceDisplay = 150f;
    private const float MaxGearTravelSeconds = 40f;
    private const float FailedWaypointRadiusDisplay = 400f;

    private const float ProgressDistanceDisplay = 40f;
    private const float MaxStuckBeforeSkipSeconds = 12f;
    private const float VisitedCellSizeDisplay = 150f;
    private const float MaxNoNewGroundSeconds = 20f;

    private float GetDistanceMeters(Entity target) =>
        SubmarineHelper.DisplayToMeters(Vector2.Distance(character.WorldPosition, target.WorldPosition));

    // ------------------------------------------------------------------
    // GO-TO OBJECTIVE
    // ------------------------------------------------------------------

    /// <summary>
    /// Travel with the game's own go-to objective: it handles pathing in and around the sub, caves, doors and the scooter.
    /// It has to be a registered subobjective, because outside the sub HumanAIController looks it up to decide when to use waypoints.
    /// </summary>
    private void EnsureGoTo(ISpatialEntity target, bool allowOutside)
    {
        if (_goTo != null && _goTo.Target == target && _goTo.AllowGoingOutside == allowOutside && SubObjectives.Contains(_goTo)) return;

        ClearGoTo();
        _goTo = new AIObjectiveGoTo(target, character, objectiveManager, getDivingGearIfNeeded: false)
        {
            AllowGoingOutside = allowOutside,
            CloseEnough = 90f,
            SpeakIfFails = false,
            ExtraNodeFilter = allowOutside ? IsUsableOutsideNode : null
        };
        AddSubObjective(_goTo);
    }

    private void ClearGoTo()
    {
        if (_goTo == null) return;
        RemoveSubObjective(ref _goTo);
        SteeringManager.Reset();
        PathSteering.ResetPath();
    }

    /// <summary>
    /// Stops, and forgets which ways failed.
    /// </summary>
    private void ClearTravel()
    {
        ClearGoTo();
        _returnHull = null;
        _failedReturnHulls.Clear();
        _travelFailures = 0;
        ForgetOutboundWaypoints();
    }

    // ------------------------------------------------------------------
    // LEAVING A SUB
    // ------------------------------------------------------------------

    /// <summary>
    /// The waypoints around a sub aren't linked to those of the level, so a path mixing the two can never be completed.
    /// Same rule as in AIObjectiveGoTo, which only applies it when going outside isn't allowed.
    /// </summary>
    private bool IsUsableOutsideNode(PathNode node)
    {
        bool isLevelNode = node.Waypoint.Submarine == null && node.Waypoint.Ruin == null;
        return character.CurrentHull == null && HumanAIController.UseLevelWaypoints
            ? node.Waypoint.Submarine == null
            : !isLevelNode;
    }

    /// <summary>
    /// The reachable waypoint outside the sub that is closest to the target, so that the exit path also leads around the sub.
    /// </summary>
    private WayPoint? FindOutboundWaypoint(Submarine sub, Vector2 targetWorldPos)
    {
        var connectedSubs = sub.GetConnectedSubs();
        return WayPoint.WayPointList
            .Where(wp => !wp.Removed && wp.CurrentHull == null && (wp.SpawnType & SpawnType.Path) != 0 &&
                         wp.Submarine != null && connectedSubs.Contains(wp.Submarine) &&
                         wp.linkedTo.Any(e => e is WayPoint linked && !wp.ObstructedConnections.Contains(linked)) &&
                         !IsNearFailedWaypoint(wp))
            .MinBy(wp => Vector2.DistanceSquared(targetWorldPos, wp.WorldPosition));
    }

    private bool IsNearFailedWaypoint(WayPoint waypoint) =>
        _failedOutboundWaypoints.Any(failed => Vector2.Distance(failed.WorldPosition, waypoint.WorldPosition) < FailedWaypointRadiusDisplay);

    private void ForgetOutboundWaypoints()
    {
        _outboundWaypoint = null;
        _failedOutboundWaypoints.Clear();
    }

    // ------------------------------------------------------------------
    // FETCHING ITEMS ON THE SUB
    // ------------------------------------------------------------------

    /// <summary>
    /// Stick to the item the bot is already heading for. The ranking depends on the distance, so choosing anew
    /// every tick can make the bot turn back and forth between two similar items.
    /// </summary>
    private Item? CurrentGearTargetOr(Func<Item?> find)
    {
        var current = _currentGearTarget;
        bool available = current != null && !current.Removed && !_unreachableGear.Contains(current) &&
                         !MonsterLootHelper.IsItemIgnored(current, character) &&
                         !(current.GetRootInventoryOwner() is Character owner && owner != character);
        return available ? current : find();
    }

    /// <summary>
    /// Returns true once the item is within reach. If it can't be reached, it ends up in the unreachable gear.
    /// </summary>
    private bool WalkToItem(Item item, float deltaTime)
    {
        if (_currentGearTarget != item)
        {
            _currentGearTarget = item;
            _targetElapsedTimer = 0f;
            ClearGoTo();
        }

        _targetElapsedTimer += deltaTime;

        if (Vector2.Distance(character.WorldPosition, item.WorldPosition) <= PickupDistanceDisplay)
        {
            ClearGoTo();
            return true;
        }

        // The go-to abandons itself when there has been no path for a few seconds
        bool noPath = _goTo?.Target == item && _goTo.Abandon;
        if (noPath || _targetElapsedTimer > MaxGearTravelSeconds)
        {
            MarkGearUnreachable(item);
            return false;
        }

        EnsureGoTo(item, allowOutside: false);
        return false;
    }

    private void MarkGearUnreachable(Item item)
    {
        _unreachableGear.Add(item);
        _currentGearTarget = null;
        ClearGoTo();
    }

    // ------------------------------------------------------------------
    // GETTING STUCK
    // ------------------------------------------------------------------

    /// <summary>
    /// The bot is stuck if it stays in place, but also if it keeps circling around the same spots, e.g. in front of
    /// an item inside a wall. The distance to the target says little: the way there may lead away from it at first.
    /// </summary>
    private bool IsStuck(float deltaTime)
    {
        var position = character.WorldPosition;

        bool hasMoved = Vector2.Distance(position, _lastProgressPos) >= ProgressDistanceDisplay;
        if (hasMoved) _lastProgressPos = position;
        _noProgressTimer = hasMoved ? 0f : _noProgressTimer + deltaTime;

        var cell = new Point(
            (int)MathF.Floor(position.X / VisitedCellSizeDisplay),
            (int)MathF.Floor(position.Y / VisitedCellSizeDisplay));
        bool isNewGround = _visitedCells.Add(cell);
        _noNewGroundTimer = isNewGround ? 0f : _noNewGroundTimer + deltaTime;

        return _noProgressTimer > MaxStuckBeforeSkipSeconds || _noNewGroundTimer > MaxNoNewGroundSeconds;
    }

    private void ResetProgressTracking()
    {
        _lastProgressPos = character.WorldPosition;
        _noProgressTimer = 0f;
        _noNewGroundTimer = 0f;
    }
}
