using System;
using System.Collections.Generic;
using System.Linq;
using Barotrauma;
using Barotrauma.Items.Components;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace LootNearbyMonsters;

/// <summary>
/// The game's path steering operates doors one by one. In an airlock whose doors close each other it reopens the door behind the bot,
/// because it wants a door open until the bot is well past it, or always if the door is set to BotsShouldKeepOpen.
/// During that check, doors the bot must leave alone are presented as "open, and to be kept open", which makes the game skip them.
/// Only affects bots that are carrying out the loot order.
/// </summary>
[HarmonyPatch(typeof(IndoorsSteeringManager), "CheckDoorsInPath")]
public static class AirlockDoorPatch
{
    private const float DoorClearanceDisplay = 40f;

    private static readonly AccessTools.FieldRef<Door, bool> IsOpenField =
        AccessTools.FieldRefAccess<Door, bool>("isOpen");
    private static readonly AccessTools.FieldRef<Door, bool> KeepOpenField =
        AccessTools.FieldRefAccess<Door, bool>("<BotsShouldKeepOpen>k__BackingField");

    public readonly record struct HiddenDoor(Door Door, bool KeepOpen);

    [HarmonyPrefix]
    public static void Prefix(IndoorsSteeringManager __instance, Character ___character, out List<HiddenDoor>? __state)
    {
        __state = null;
        if (__instance.CurrentPath == null || ___character?.AIController is not HumanAIController humanAI) return;
        if (humanAI.ObjectiveManager?.CurrentObjective is not AIObjectiveLootNearbyMonsters) return;

        foreach (var door in GetDoorsToLeaveAlone(___character, __instance.CurrentPath))
        {
            __state ??= new List<HiddenDoor>();
            if (__state.Any(h => h.Door == door)) continue;
            __state.Add(new HiddenDoor(door, KeepOpenField(door)));
            IsOpenField(door) = true;
            KeepOpenField(door) = true;
        }
    }

    // A finalizer also runs if the original throws, so the doors are always restored.
    [HarmonyFinalizer]
    public static void Finalizer(List<HiddenDoor>? __state)
    {
        if (__state == null) return;
        foreach (var hidden in __state)
        {
            // Only closed doors get hidden
            IsOpenField(hidden.Door) = false;
            KeepOpenField(hidden.Door) = hidden.KeepOpen;
        }
    }

    private static List<Door> GetDoorsToLeaveAlone(Character bot, SteeringPath path)
    {
        var result = new List<Door>();
        Door? first = null;
        int firstIndex = -1;
        for (int i = 0; i < path.Nodes.Count; i++)
        {
            var second = path.Nodes[i].ConnectedDoor;
            if (second?.LinkedGap == null || second == first) continue;

            // Wrecks are flooded already
            bool isWreck = SubmarineHelper.IsWreck(second.Item.Submarine);
            if (first != null && !isWreck && GetAirlock(first, second) is { } airlock)
            {
                var (blockFirst, blockSecond) = AirlockRules.GetBlockedDoors(
                    GetPosition(bot, path.CurrentIndex, airlock, first, second, firstIndex, i),
                    firstOpen: first.IsOpen || first.IsBroken,
                    secondOpen: second.IsOpen || second.IsBroken);
                if (blockFirst) result.Add(first);
                if (blockSecond) result.Add(second);
            }
            first = second;
            firstIndex = i;
        }
        return result;
    }

    private static AirlockPosition GetPosition(Character bot, int currentIndex, Hull airlock, Door first, Door second, int firstIndex, int secondIndex)
    {
        if (bot.CurrentHull == airlock)
        {
            return IsClearOf(bot, first) ? AirlockPosition.Inside : AirlockPosition.Approaching;
        }
        // The path may still point at the second door just after the bot went through it
        bool past = currentIndex > secondIndex ||
                    (currentIndex == secondIndex && currentIndex > firstIndex && GetDistance(bot, second) < GetDistance(bot, first));
        return past ? AirlockPosition.Past : AirlockPosition.Approaching;
    }

    private static float GetDistance(Character bot, Door door) => Vector2.Distance(bot.WorldPosition, door.Item.WorldPosition);

    /// <summary>
    /// The room between the two doors, provided that one of them leads outside.
    /// </summary>
    private static Hull? GetAirlock(Door first, Door second)
    {
        if (first.LinkedGap.IsRoomToRoom && second.LinkedGap.IsRoomToRoom) return null;
        return first.LinkedGap.linkedTo.OfType<Hull>().FirstOrDefault(h => second.LinkedGap.linkedTo.Contains(h));
    }

    private static bool IsClearOf(Character bot, Door door)
    {
        var delta = bot.WorldPosition - door.Item.WorldPosition;
        return Math.Abs(door.LinkedGap.IsHorizontal ? delta.X : delta.Y) >= DoorClearanceDisplay;
    }
}
