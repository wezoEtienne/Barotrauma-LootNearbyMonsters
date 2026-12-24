using System;
using System.Collections.Generic;
using System.Linq;
using Barotrauma;
using Microsoft.Xna.Framework;

namespace LootNearbyMonsters;

public static class MonsterLootHelper
{
    public static float DisplayToMeters(float displayDistance)
    {
        return displayDistance * Math.Max(0.0001f, Physics.DisplayToRealWorldRatio);
    }

    public static float MetersToDisplay(float meters)
    {
        return meters / Math.Max(0.0001f, Physics.DisplayToRealWorldRatio);
    }

    public static float GetDistanceFromSubDisplay(Vector2 worldPos, Submarine? sub)
    {
        sub ??= Submarine.MainSub;
        if (sub == null) return float.MaxValue;

        var hulls = sub.GetHulls(alsoFromConnectedSubs: true);
        if (hulls == null || hulls.Count == 0)
        {
            return Vector2.Distance(worldPos, sub.WorldPosition);
        }

        float minDist = float.MaxValue;
        foreach (var hull in hulls)
        {
            if (hull == null || hull.Removed) continue;
            float halfW = hull.Rect.Width * 0.5f;
            float halfH = hull.Rect.Height * 0.5f;
            float dx = Math.Max(0f, Math.Abs(worldPos.X - hull.WorldPosition.X) - halfW);
            float dy = Math.Max(0f, Math.Abs(worldPos.Y - hull.WorldPosition.Y) - halfH);
            float d = MathF.Sqrt(dx * dx + dy * dy);
            if (d < minDist) minDist = d;
        }
        return minDist;
    }

    public static bool IsItemIgnored(Item? item, Character? bot)
    {
        if (item == null || item.Removed) return true;

        // Walk up container chain so items inside an ignored locker/cabinet/crate are also ignored
        var current = item;
        var humanAI = bot?.AIController as HumanAIController;
        int depth = 0;
        while (current != null && depth++ < 8)
        {
            if (current.OrderedToBeIgnored)
            {
                return true;
            }
            if (bot != null && current.IgnoreByAI(bot))
            {
                return true;
            }
            if (humanAI != null && humanAI.IgnoredItems.Contains(current))
            {
                return true;
            }
            current = current.Container;
        }
        return false;
    }

    public static bool IsInsideFriendlySub(Character? c, Submarine? mainSub)
    {
        if (c == null || c.CurrentHull == null || mainSub == null) return false;
        return c.CurrentHull.Submarine == mainSub || mainSub.GetConnectedSubs().Contains(c.CurrentHull.Submarine);
    }

    public static bool IsLootableMonster(Character? c, Character? bot = null)
    {
        if (c == null || c.Removed || !c.IsDead) return false;
        if (c.IsOnPlayerTeam || c.IsPet) return false;

        // Monsters are non-human OR husk-infected corpses
        if (c.IsHuman && !c.IsHusk) return false;

        if (c.Inventory == null) return false;
        return GetLootableItems(c, bot).Count > 0;
    }

    public static List<Item> GetLootableItems(Character corpse, Character? bot = null)
    {
        var result = new List<Item>();
        if (corpse?.Inventory == null) return result;

        foreach (var item in corpse.Inventory.GetAllItems(checkForDuplicates: true))
        {
            if (item == null || item.Removed || item.Condition <= 0f) continue;
            if (IsItemIgnored(item, bot)) continue;
            result.Add(item);
        }
        return result;
    }

    public static List<Character> FindDeadMonstersInRange(
        Submarine? mainSub,
        float rangeMeters,
        ISet<Character>? ignoredTargets = null,
        Character? bot = null)
    {
        mainSub ??= Submarine.MainSub;
        if (mainSub == null) return new List<Character>();

        float maxDisplayDist = MetersToDisplay(rangeMeters);
        var found = new List<Character>();

        foreach (var c in Character.CharacterList)
        {
            if (ignoredTargets != null && ignoredTargets.Contains(c)) continue;
            if (!IsLootableMonster(c, bot)) continue;

            float distFromSub = GetDistanceFromSubDisplay(c.WorldPosition, mainSub);
            if (distFromSub <= maxDisplayDist)
            {
                found.Add(c);
            }
        }
        return found;
    }

    public static Character? FindNearestMonsterInRange(
        Character bot,
        Submarine? mainSub,
        float rangeMeters,
        ISet<Character>? ignoredTargets)
    {
        var candidates = FindDeadMonstersInRange(mainSub, rangeMeters, ignoredTargets, bot);
        if (candidates.Count == 0) return null;

        return candidates
            .OrderBy(c => Vector2.DistanceSquared(bot.WorldPosition, c.WorldPosition))
            .FirstOrDefault();
    }

    public static string GetMonsterDisplayName(Character c)
    {
        if (c == null) return "Monster";
        if (!string.IsNullOrWhiteSpace(c.DisplayName)) return c.DisplayName;
        if (!string.IsNullOrWhiteSpace(c.Name)) return c.Name;
        return c.SpeciesName.IsEmpty ? "Monster" : c.SpeciesName.ToString();
    }

    public static bool HasFreeInventorySlot(Character bot)
    {
        if (bot?.Inventory == null) return false;
        for (int i = 0; i < bot.Inventory.Capacity; i++)
        {
            if (bot.Inventory.GetItemAt(i) == null)
            {
                return true;
            }
        }
        return false;
    }

    public static int CountFreeInventorySlots(Character bot)
    {
        if (bot?.Inventory == null) return 0;
        int free = 0;
        for (int i = 0; i < bot.Inventory.Capacity; i++)
        {
            if (bot.Inventory.GetItemAt(i) == null) free++;
        }
        return free;
    }

    public static bool IsSubInventoryFriendly(Item? item, Character bot)
    {
        if (item == null || item.Removed) return false;
        var sub = item.Submarine;
        if (sub == null) return false;
        if (sub == Submarine.MainSub) return true;
        return sub.TeamID == bot.TeamID && sub.Info != null && !sub.Info.IsOutpost;
    }
}
