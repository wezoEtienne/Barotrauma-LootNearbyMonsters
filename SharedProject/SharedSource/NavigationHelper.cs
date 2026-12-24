using System;
using System.Collections.Generic;
using System.Linq;
using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;

namespace LootNearbyMonsters;

public sealed class NavigationHelper
{
    private const float BreadcrumbSpacingDisplay = 180f;
    private const float BreadcrumbReachedDisplay = 170f;
    private const float DoorOpenDistanceDisplay = 160f;
    private const float StuckTimeThreshold = 2.6f;
    private const float StuckMoveThresholdDisplay = 40f;

    private readonly List<Vector2> _breadcrumbs = new();
    private Vector2 _lastProgressPos;
    private float _stuckTimer;
    private float _escapeTimer;
    private Vector2 _escapeDir;
    private float _targetStuckTotalTimer;

    public IReadOnlyList<Vector2> Breadcrumbs => _breadcrumbs;
    public bool IsStuck => _stuckTimer > StuckTimeThreshold;
    public float TotalStuckSeconds => _targetStuckTotalTimer;

    public void ResetProgressTracking(Vector2 currentPos)
    {
        _lastProgressPos = currentPos;
        _stuckTimer = 0f;
        _escapeTimer = 0f;
        _targetStuckTotalTimer = 0f;
    }

    public void ClearBreadcrumbs()
    {
        _breadcrumbs.Clear();
    }

    public void RecordBreadcrumb(Character bot)
    {
        if (bot.CurrentHull != null)
        {
            // Keep only the exit point near the hull when leaving
            if (_breadcrumbs.Count > 0 && Vector2.Distance(_breadcrumbs[^1], bot.WorldPosition) > BreadcrumbSpacingDisplay * 2f)
            {
                _breadcrumbs.Clear();
            }
            return;
        }

        if (Level.Loaded != null && Level.Loaded.IsPositionInsideWall(bot.WorldPosition))
        {
            return;
        }

        if (_breadcrumbs.Count == 0)
        {
            _breadcrumbs.Add(bot.WorldPosition);
            return;
        }

        // Simplify loops if bot moved back close to an earlier breadcrumb
        for (int i = _breadcrumbs.Count - 2; i >= 0; i--)
        {
            if (Vector2.Distance(bot.WorldPosition, _breadcrumbs[i]) < BreadcrumbSpacingDisplay * 0.75f)
            {
                _breadcrumbs.RemoveRange(i + 1, _breadcrumbs.Count - (i + 1));
                return;
            }
        }

        if (Vector2.Distance(bot.WorldPosition, _breadcrumbs[^1]) >= BreadcrumbSpacingDisplay)
        {
            _breadcrumbs.Add(bot.WorldPosition);
        }
    }

    public bool TryGetNextRetreatBreadcrumb(Character bot, out Vector2 nextPoint)
    {
        nextPoint = Vector2.Zero;
        while (_breadcrumbs.Count > 0)
        {
            var last = _breadcrumbs[^1];
            if (Vector2.Distance(bot.WorldPosition, last) < BreadcrumbReachedDisplay)
            {
                _breadcrumbs.RemoveAt(_breadcrumbs.Count - 1);
                continue;
            }
            nextPoint = last;
            return true;
        }
        return false;
    }

    public static bool IsInsideCave(Vector2 worldPos)
    {
        if (Level.Loaded?.Caves == null) return false;
        foreach (var cave in Level.Loaded.Caves)
        {
            if (cave?.Area == null) continue;
            if (cave.Area.Contains((int)worldPos.X, (int)worldPos.Y))
            {
                return true;
            }
        }
        return false;
    }

    public static void TryOpenNearbyDoors(Character bot)
    {
        if (bot == null || bot.Removed) return;

        foreach (var door in Door.DoorList)
        {
            if (door == null || door.Item == null || door.Item.Removed) continue;
            if (door.IsOpen || door.IsJammed || door.IsStuck || door.IsBroken) continue;

            float dist = Vector2.Distance(bot.WorldPosition, door.Item.WorldPosition);
            if (dist > DoorOpenDistanceDisplay) continue;

            // Only open doors the bot has access to
            if (!door.HasAccess(bot)) continue;

            door.TrySetState(open: true, isNetworkMessage: false, sendNetworkMessage: false);
        }
    }

    public static Door? FindBestAirlockDoor(Character bot, Submarine? sub)
    {
        sub ??= Submarine.MainSub;
        if (sub == null) return null;

        Door? bestDoor = null;
        float bestDist = float.MaxValue;

        foreach (var door in Door.DoorList)
        {
            if (door == null || door.Item == null || door.Item.Removed) continue;
            if (door.Item.Submarine != sub && !(door.Item.Submarine != null && sub.GetConnectedSubs().Contains(door.Item.Submarine)))
                continue;
            if (door.IsJammed || door.IsStuck || door.IsBroken) continue;

            var gap = door.LinkedGap;
            if (gap == null || gap.IsRoomToRoom) continue; // Only exterior/airlock doors!

            float dist = Vector2.Distance(bot.WorldPosition, door.Item.WorldPosition);
            if (dist < bestDist)
            {
                bestDist = dist;
                bestDoor = door;
            }
        }

        return bestDoor;
    }

    public static Vector2? FindCaveWayPointPathStep(Vector2 fromWorld, Vector2 toWorld)
    {
        if (WayPoint.WayPointList == null || WayPoint.WayPointList.Count == 0) return null;

        var caveNodes = WayPoint.WayPointList
            .Where(wp => wp != null && !wp.Removed && (wp.Cave != null || wp.Tunnel != null))
            .ToList();
        if (caveNodes.Count < 2) return null;

        WayPoint? startNode = null;
        float startDist = float.MaxValue;
        WayPoint? endNode = null;
        float endDist = float.MaxValue;

        foreach (var wp in caveNodes)
        {
            float ds = Vector2.DistanceSquared(fromWorld, wp.WorldPosition);
            if (ds < startDist) { startDist = ds; startNode = wp; }
            float de = Vector2.DistanceSquared(toWorld, wp.WorldPosition);
            if (de < endDist) { endDist = de; endNode = wp; }
        }

        if (startNode == null || endNode == null || startNode == endNode) return null;
        if (startDist > 1200f * 1200f || endDist > 1200f * 1200f) return null;

        // Lightweight A* over cave/tunnel waypoints
        var open = new List<WayPoint> { startNode };
        var cameFrom = new Dictionary<WayPoint, WayPoint>();
        var gScore = new Dictionary<WayPoint, float> { [startNode] = 0f };
        var fScore = new Dictionary<WayPoint, float> { [startNode] = Vector2.Distance(startNode.WorldPosition, endNode.WorldPosition) };
        var closed = new HashSet<WayPoint>();

        int iterations = 0;
        while (open.Count > 0 && iterations++ < 200)
        {
            WayPoint current = open[0];
            float bestF = fScore.GetValueOrDefault(current, float.MaxValue);
            for (int i = 1; i < open.Count; i++)
            {
                float f = fScore.GetValueOrDefault(open[i], float.MaxValue);
                if (f < bestF) { bestF = f; current = open[i]; }
            }

            if (current == endNode)
            {
                // Walk back to first step after startNode
                var step = current;
                while (cameFrom.TryGetValue(step, out var prev) && prev != startNode)
                {
                    step = prev;
                }
                return step.WorldPosition;
            }

            open.Remove(current);
            closed.Add(current);

            var neighbors = new HashSet<WayPoint>();
            current.GetLinkedEntities(neighbors, maxDepth: 1);
            foreach (var neighbor in neighbors)
            {
                if (neighbor == null || neighbor.Removed || closed.Contains(neighbor)) continue;
                float tentativeG = gScore[current] + Vector2.Distance(current.WorldPosition, neighbor.WorldPosition);
                if (tentativeG < gScore.GetValueOrDefault(neighbor, float.MaxValue))
                {
                    cameFrom[neighbor] = current;
                    gScore[neighbor] = tentativeG;
                    fScore[neighbor] = tentativeG + Vector2.Distance(neighbor.WorldPosition, endNode.WorldPosition);
                    if (!open.Contains(neighbor)) open.Add(neighbor);
                }
            }
        }

        return null;
    }

    public bool HasDirectWallObstruction(Vector2 fromWorld, Vector2 toWorld)
    {
        if (Level.Loaded == null) return false;

        Vector2 delta = toWorld - fromWorld;
        float dist = delta.Length();
        if (dist < 40f) return false;

        int samples = Math.Clamp((int)(dist / 80f), 2, 24);
        for (int i = 1; i < samples; i++)
        {
            Vector2 sample = fromWorld + delta * (i / (float)samples);
            if (Level.Loaded.IsPositionInsideWall(sample))
            {
                return true;
            }
        }
        return false;
    }

    public Vector2 ChooseEscapeDirection(Vector2 currentPos, Vector2 goalPos)
    {
        Vector2 toGoal = goalPos - currentPos;
        if (toGoal.LengthSquared() < 1f) toGoal = new Vector2(0, 1);
        toGoal.Normalize();

        float baseAngle = MathF.Atan2(toGoal.Y, toGoal.X);
        float[] offsets = { 1.1f, -1.1f, 1.8f, -1.8f, 2.5f, -2.5f, 0.5f, -0.5f };

        Vector2 bestDir = new Vector2(-toGoal.Y, toGoal.X);
        float bestClearance = -1f;

        foreach (var offset in offsets)
        {
            float a = baseAngle + offset;
            Vector2 dir = new Vector2(MathF.Cos(a), MathF.Sin(a));
            float clearance = 0f;
            for (float d = 80f; d <= 400f; d += 80f)
            {
                if (Level.Loaded != null && Level.Loaded.IsPositionInsideWall(currentPos + dir * d))
                {
                    break;
                }
                clearance = d;
            }
            if (clearance > bestClearance)
            {
                bestClearance = clearance;
                bestDir = dir;
            }
        }

        return bestDir;
    }

    public void UpdateOutsideSteering(
        Character bot,
        SteeringManager steering,
        Vector2 goalWorldPos,
        float deltaTime,
        Item? scooter,
        bool allowScooter)
    {
        TryOpenNearbyDoors(bot);

        // Progress / stuck detection
        if (Vector2.Distance(bot.WorldPosition, _lastProgressPos) >= StuckMoveThresholdDisplay)
        {
            _lastProgressPos = bot.WorldPosition;
            _stuckTimer = 0f;
        }
        else
        {
            _stuckTimer += deltaTime;
            _targetStuckTotalTimer += deltaTime;
        }

        Vector2 steerTargetWorld = goalWorldPos;

        if (_escapeTimer > 0f)
        {
            _escapeTimer -= deltaTime;
            steerTargetWorld = bot.WorldPosition + _escapeDir * 350f;
        }
        else if (_stuckTimer > StuckTimeThreshold)
        {
            _escapeDir = ChooseEscapeDirection(bot.WorldPosition, goalWorldPos);
            _escapeTimer = 1.6f;
            _stuckTimer = 0f;
            steerTargetWorld = bot.WorldPosition + _escapeDir * 350f;
        }
        else if (HasDirectWallObstruction(bot.WorldPosition, goalWorldPos))
        {
            var caveStep = FindCaveWayPointPathStep(bot.WorldPosition, goalWorldPos);
            if (caveStep.HasValue)
            {
                steerTargetWorld = caveStep.Value;
            }
        }

        Vector2 targetSim = steerTargetWorld * Physics.DisplayToSimRation;
        steering.Reset();
        steering.SteeringSeek(targetSim, 10f);
        steering.SteeringAvoid(deltaTime, lookAheadDistance: 120f, weight: 8f);

        // Activate underwater scooter when swimming outside!
        if (allowScooter && scooter != null && !scooter.Removed && bot.InWater)
        {
            var battery = EquipmentHelper.GetBatteryInItem(scooter);
            if (battery == null || battery.ConditionPercentage <= 5f)
            {
                EquipmentHelper.TryAutoSwapBattery(bot, scooter);
                battery = EquipmentHelper.GetBatteryInItem(scooter);
            }

            if (battery != null && battery.ConditionPercentage > 2f)
            {
                EquipmentHelper.EquipItemInHands(bot, scooter);
                bot.CursorPosition = bot.Submarine != null
                    ? steerTargetWorld - bot.Submarine.WorldPosition
                    : steerTargetWorld;
                bot.SetInput(InputType.Aim, hit: false, held: true);
                bot.SetInput(InputType.Use, hit: false, held: true);
            }
        }
    }
}
