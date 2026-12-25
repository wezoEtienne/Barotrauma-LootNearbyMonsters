using System;
using System.Collections.Generic;
using System.Linq;
using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;

namespace LootNearbyMonsters;

public static class MonsterLootHelper
{
    // The small eggs, which fit in an inventory. The big ones in nests either need both hands or can't be picked up.
    private static readonly HashSet<Identifier> EggIdentifiers = new() { new("smallcrawleregg"), new("smallmudraptoregg") };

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
            // The game tags monster eggs as ignored by bots, but this order is meant to collect them
            if (bot != null && !IsMonsterEgg(current) && current.IgnoreByAI(bot))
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

    public static bool IsMonsterEgg(Item item) => EggIdentifiers.Contains(item.Prefab.Identifier);

    /// <summary>
    /// An item floating or lying outside that the bot can simply pick up and carry in its inventory.
    /// </summary>
    private static bool IsLooseItem(Item? item, Character? bot, bool inWreck = false)
    {
        if (item == null || item.Removed || item.Condition <= 0f) return false;
        if (item.ParentInventory != null) return false;
        if (inWreck ? !IsLootableWreck(item.Submarine) : item.Submarine != null || item.CurrentHull != null) return false;
        if (!item.AllowedSlots.Contains(InvSlotType.Any)) return false;
        if (!item.GetComponents<Pickable>().Any(p => p.CanBePicked)) return false;
        // Minerals and plants still attached to a wall need a tool
        if (item.GetComponents<Holdable>().Any(h => h.Attached)) return false;
        if (!item.IsInteractable(bot) || item.Illegitimate) return false;
        return !ExplodesOnImpact(item) && !IsItemIgnored(item, bot);
    }

    /// <summary>
    /// Volatile things (nitroglycerin, eggs shot by a broodmother...) are too dangerous to bring back.
    /// The small eggs only burst outside, so they are fine once picked up.
    /// </summary>
    private static bool ExplodesOnImpact(Item item)
    {
        if (IsMonsterEgg(item)) return false;
        foreach (var effect in item.GetStatusEffectsOfType(ActionType.OnImpact))
        {
            if (effect.Explosions.Any()) return true;
        }
        return false;
    }

    /// <summary>
    /// Loot targets are dead monsters and loose items, e.g. eggs, or anything with loot inside wrecks.
    /// </summary>
    public static bool IsLootTarget(Entity? target, Character bot, bool wrecks) => wrecks ? IsWreckLootTarget(target, bot) : target switch
    {
        Character monster => IsLootableMonster(monster, bot),
        Item item => IsLooseItem(item, bot),
        _ => false
    };

    /// <summary>
    /// The items to take from a target. Loose items often lie together, so all of those within reach are taken at once.
    /// </summary>
    public static List<Item> GetLootableItems(Entity target, Character bot, float reach)
    {
        if (target is Character corpse) return GetLootableItems(corpse, bot);
        bool inWreck = target.Submarine != null;
        if (target is Item container && !IsLooseItem(container, bot, inWreck)) return GetContainerLoot(container, bot);
        return Item.ItemList
            .Where(i => i.Submarine == target.Submarine && IsLooseItem(i, bot, inWreck) &&
                        (!inWreck || i == target || i.CurrentHull == bot.CurrentHull) &&
                        Vector2.Distance(i.WorldPosition, bot.WorldPosition) <= reach)
            .ToList();
    }

    // ------------------------------------------------------------------
    // WRECKS
    // ------------------------------------------------------------------
    private static readonly Identifier[] WreckContainerTags =
    {
        new("container"), new("locker"), new("crate"), new("suppliescontainer"), new("storageorgan"),
        new("wreckdivingsuitcontainer"), new("wreckoxygentankcontainer"), new("wreckammoboxcontainer"),
        new("wreckweaponholder"), new("wreckextinguisherholder")
    };

    public static bool IsWreck(Submarine? sub) => sub?.Info?.IsWreck == true;

    /// <summary>
    /// A wreck taken over by a living thalamus is far too dangerous for a bot on its own.
    /// </summary>
    public static bool IsThalamusAlive(Submarine wreck) => wreck.WreckAI?.IsAlive == true;

    private static bool IsLootableWreck(Submarine? sub) => IsWreck(sub) && !IsThalamusAlive(sub!);

    public static List<Submarine> FindWrecksInRange(Submarine? mainSub, float rangeMeters)
    {
        mainSub ??= Submarine.MainSub;
        if (mainSub == null) return new List<Submarine>();
        float range = MetersToDisplay(rangeMeters);
        return Submarine.Loaded.Where(sub =>
        {
            if (!IsWreck(sub)) return false;
            // Measure to the closest edge of the wreck
            var half = new Vector2(sub.Borders.Width, sub.Borders.Height) * 0.5f;
            var closest = Vector2.Clamp(mainSub.WorldPosition, sub.WorldPosition - half, sub.WorldPosition + half);
            return GetDistanceFromSubDisplay(closest, mainSub) <= range;
        }).ToList();
    }

    public static List<Entity> FindWreckLoot(IReadOnlyCollection<Submarine> wrecks, ISet<Entity> ignoredTargets, Character bot)
    {
        if (wrecks.Count == 0) return new List<Entity>();
        return Character.CharacterList.Cast<Entity>().Concat(Item.ItemList)
            .Where(e => e.Submarine != null && wrecks.Contains(e.Submarine) && !ignoredTargets.Contains(e) && IsWreckLootTarget(e, bot))
            .ToList();
    }

    private static bool IsWreckLootTarget(Entity? target, Character bot)
    {
        if (target == null || target.Removed || !IsLootableWreck(target.Submarine)) return false;
        return target switch
        {
            Character corpse => corpse.IsDead && !corpse.IsOnPlayerTeam && !corpse.IsPet && GetLootableItems(corpse, bot).Count > 0,
            Item item => IsLooseItem(item, bot, inWreck: true) || GetContainerLoot(item, bot).Count > 0,
            _ => false
        };
    }

    private static List<Item> GetContainerLoot(Item container, Character bot)
    {
        var result = new List<Item>();
        if (container.ParentInventory != null || !WreckContainerTags.Any(tag => container.HasTag(tag))) return result;
        if (!container.HasAccess(bot) || IsItemIgnored(container, bot)) return result;

        foreach (var component in container.GetComponents<ItemContainer>())
        {
            if (component.Locked) continue;
            result.AddRange(component.Inventory.AllItems.Where(item =>
                !item.Removed && item.Condition > 0f && item.AllowedSlots.Contains(InvSlotType.Any) &&
                item.IsInteractable(bot) && !item.Illegitimate && !ExplodesOnImpact(item) && !IsItemIgnored(item, bot)));
        }
        return result;
    }

    /// <summary>
    /// The clothes, ID card and headset of dead people aren't worth the space.
    /// </summary>
    private static bool IsWornByHuman(Character corpse, Item item)
    {
        if (!corpse.IsHuman || corpse.IsHusk) return false;
        for (int i = 0; i < corpse.Inventory.Capacity; i++)
        {
            if (corpse.Inventory.SlotTypes[i] is InvSlotType.Any or InvSlotType.LeftHand or InvSlotType.RightHand) continue;
            if (corpse.Inventory.GetItemAt(i) == item) return true;
        }
        return false;
    }

    public static string GetTargetDisplayName(Entity target) => target switch
    {
        Character monster => GetMonsterDisplayName(monster),
        Item item => item.Name,
        _ => "loot"
    };

    /// <summary>
    /// E.g. "8 Alien Blood, 1 Swim Bladder".
    /// </summary>
    public static string FormatCounts(IEnumerable<string> itemNames)
    {
        return string.Join(", ", itemNames.GroupBy(name => name).Select(group => $"{group.Count()} {group.Key}"));
    }

    public static bool IsInsideFriendlySub(Entity? target, Submarine? mainSub)
    {
        var c = target as Character;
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
            // E.g. a diving suit worn by a husk: it can only be worn, not carried
            if (!item.AllowedSlots.Contains(InvSlotType.Any)) continue;
            if (IsWornByHuman(corpse, item)) continue;
            result.Add(item);
        }
        return result;
    }

    public static List<Entity> FindLootTargetsInRange(
        Submarine? mainSub,
        float rangeMeters,
        ISet<Entity>? ignoredTargets,
        Character bot)
    {
        mainSub ??= Submarine.MainSub;
        if (mainSub == null) return new List<Entity>();

        float maxDisplayDist = MetersToDisplay(rangeMeters);
        var found = new List<Entity>();

        foreach (var c in Character.CharacterList.Cast<Entity>().Concat(Item.ItemList))
        {
            if (ignoredTargets != null && ignoredTargets.Contains(c)) continue;
            if (!IsLootTarget(c, bot, wrecks: false)) continue;

            float distFromSub = GetDistanceFromSubDisplay(c.WorldPosition, mainSub);
            if (distFromSub <= maxDisplayDist)
            {
                found.Add(c);
            }
        }
        return found;
    }

    public static string GetMonsterDisplayName(Character c)
    {
        if (c == null) return "Monster";
        if (!string.IsNullOrWhiteSpace(c.DisplayName)) return c.DisplayName;
        if (!string.IsNullOrWhiteSpace(c.Name)) return c.Name;
        return c.SpeciesName.IsEmpty ? "Monster" : c.SpeciesName.ToString();
    }

    /// <summary>
    /// The inside of the backpack or belt the bot is wearing, if any.
    /// </summary>
    private static ItemInventory? GetWornBagInventory(Character bot)
    {
        return bot.Inventory?.GetItemInLimbSlot(InvSlotType.Bag)?.GetComponent<ItemContainer>()?.Inventory;
    }

    public static bool HasRoomForLoot(Character bot)
    {
        return CountFreeSlots(bot) > 0 || GetWornBagInventory(bot) is { } bag && !bag.IsFull();
    }

    /// <summary>
    /// Puts the item in the worn backpack or belt, or in the bot's own slots if it doesn't fit there.
    /// </summary>
    public static bool TryTakeLoot(Character bot, Item item)
    {
        if (GetWornBagInventory(bot) is { } bag && bag.CanBePut(item) && bag.TryPutItem(item, bot)) return true;
        return bot.Inventory.IsAnySlotAvailable(item) && bot.Inventory.TryPutItem(item, bot, CharacterInventory.AnySlot);
    }

    /// <summary>
    /// False if the item is gone or in use, e.g. a looted oxygen tank that is now in the suit.
    /// </summary>
    public static bool IsCarryingLoot(Character bot, Item item)
    {
        return !item.Removed && item.ParentInventory != null &&
               (item.ParentInventory == bot.Inventory || item.ParentInventory == GetWornBagInventory(bot));
    }

    /// <summary>
    /// Free general-purpose slots. Empty clothing and hand slots don't count, loot can't go there.
    /// </summary>
    public static int CountFreeSlots(Character bot)
    {
        if (bot?.Inventory == null) return 0;
        int count = 0;
        for (int i = 0; i < bot.Inventory.Capacity; i++)
        {
            if (bot.Inventory.SlotTypes[i] == InvSlotType.Any && bot.Inventory.GetItemAt(i) == null) count++;
        }
        return count;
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
