using System;
using System.Collections.Generic;
using System.Linq;
using Barotrauma;
using Microsoft.Xna.Framework;

namespace LootNearbyMonsters;

/// <summary>
/// Distances, and questions about submarines and wrecks. "Display" distances are in the game's world units (pixels).
/// </summary>
public static class SubmarineHelper
{
    private static float MetersPerDisplayUnit => Math.Max(0.0001f, Physics.DisplayToRealWorldRatio);

    public static float DisplayToMeters(float displayDistance) => displayDistance * MetersPerDisplayUnit;

    public static float MetersToDisplay(float meters) => meters / MetersPerDisplayUnit;

    /// <summary>
    /// The distance to the closest room of the sub or of the subs docked to it.
    /// </summary>
    public static float GetDistanceFromSubDisplay(Vector2 worldPos, Submarine sub)
    {
        var hulls = sub.GetHulls(alsoFromConnectedSubs: true);
        if (hulls == null || hulls.Count == 0)
        {
            return Vector2.Distance(worldPos, sub.WorldPosition);
        }

        float closest = float.MaxValue;
        foreach (var hull in hulls)
        {
            if (hull == null || hull.Removed) continue;
            closest = Math.Min(closest, GetDistanceFromHull(worldPos, hull));
        }
        return closest;
    }

    private static float GetDistanceFromHull(Vector2 worldPos, Hull hull)
    {
        float dx = Math.Max(0f, Math.Abs(worldPos.X - hull.WorldPosition.X) - hull.Rect.Width * 0.5f);
        float dy = Math.Max(0f, Math.Abs(worldPos.Y - hull.WorldPosition.Y) - hull.Rect.Height * 0.5f);
        return MathF.Sqrt(dx * dx + dy * dy);
    }

    /// <summary>
    /// Is this a character inside the main sub or a sub docked to it? Always false for items.
    /// </summary>
    public static bool IsInsideFriendlySub(Entity? target, Submarine? mainSub)
    {
        if (mainSub == null || target is not Character { CurrentHull: { } hull }) return false;
        return hull.Submarine == mainSub || mainSub.GetConnectedSubs().Contains(hull.Submarine);
    }

    public static bool IsWreck(Submarine? sub) => sub?.Info?.IsWreck == true;

    /// <summary>
    /// A wreck taken over by a living thalamus is far too dangerous for a bot on its own.
    /// </summary>
    public static bool IsThalamusAlive(Submarine wreck) => wreck.WreckAI?.IsAlive == true;

    public static bool IsLootableWreck(Submarine? sub) => IsWreck(sub) && !IsThalamusAlive(sub!);

    public static List<Submarine> FindWrecksInRange(Submarine? mainSub, float rangeMeters)
    {
        if (mainSub == null) return new List<Submarine>();

        float range = MetersToDisplay(rangeMeters);
        return Submarine.Loaded
            .Where(sub => IsWreck(sub) && GetDistanceFromSubDisplay(GetClosestEdge(sub, mainSub.WorldPosition), mainSub) <= range)
            .ToList();
    }

    private static Vector2 GetClosestEdge(Submarine sub, Vector2 worldPos)
    {
        var halfSize = new Vector2(sub.Borders.Width, sub.Borders.Height) * 0.5f;
        return Vector2.Clamp(worldPos, sub.WorldPosition - halfSize, sub.WorldPosition + halfSize);
    }
}
