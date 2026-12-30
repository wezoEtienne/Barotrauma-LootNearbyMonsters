using System.Collections.Generic;
using System.Linq;
using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;

namespace LootNearbyMonsters;

/// <summary>
/// Finds the things worth looting: dead monsters, loose items, and the contents of wrecks.
/// </summary>
public static class MonsterLootHelper
{
    // The small eggs, which fit in an inventory. The big ones in nests either need both hands or can't be picked up.
    private static readonly HashSet<Identifier> EggIdentifiers = new() { new("smallcrawleregg"), new("smallmudraptoregg") };

    private static readonly Identifier[] WreckContainerTags =
    {
        new("container"), new("locker"), new("crate"), new("suppliescontainer"), new("storageorgan"),
        new("wreckdivingsuitcontainer"), new("wreckoxygentankcontainer"), new("wreckammoboxcontainer"),
        new("wreckweaponholder"), new("wreckextinguisherholder")
    };

    // ------------------------------------------------------------------
    // TARGETS
    // ------------------------------------------------------------------

    /// <summary>
    /// Loot targets are dead monsters and loose items, e.g. eggs, or anything with loot inside wrecks.
    /// </summary>
    public static bool IsLootTarget(Entity? target, Character bot, bool wrecks)
    {
        if (wrecks) return IsWreckLootTarget(target, bot);
        return target switch
        {
            Character monster => IsLootableMonster(monster, bot),
            Item item => IsLooseItem(item, bot),
            _ => false
        };
    }

    public static List<Entity> FindLootTargetsInRange(Submarine? mainSub, float rangeMeters, ISet<Entity> ignoredTargets, Character bot)
    {
        if (mainSub == null) return new List<Entity>();

        float range = SubmarineHelper.MetersToDisplay(rangeMeters);
        return GetCharactersAndItems()
            .Where(e => !ignoredTargets.Contains(e) && IsLootTarget(e, bot, wrecks: false) &&
                        SubmarineHelper.GetDistanceFromSubDisplay(e.WorldPosition, mainSub) <= range)
            .ToList();
    }

    public static List<Entity> FindWreckLoot(IReadOnlyCollection<Submarine> wrecks, ISet<Entity> ignoredTargets, Character bot)
    {
        if (wrecks.Count == 0) return new List<Entity>();

        return GetCharactersAndItems()
            .Where(e => e.Submarine != null && wrecks.Contains(e.Submarine) &&
                        !ignoredTargets.Contains(e) && IsWreckLootTarget(e, bot))
            .ToList();
    }

    private static IEnumerable<Entity> GetCharactersAndItems() => Character.CharacterList.Cast<Entity>().Concat(Item.ItemList);

    private static bool IsLootableMonster(Character character, Character bot)
    {
        if (character.Removed || !character.IsDead || character.IsOnPlayerTeam || character.IsPet) return false;

        // Monsters are non-human OR husk-infected corpses
        if (character.IsHuman && !character.IsHusk) return false;

        return GetCorpseLoot(character, bot).Count > 0;
    }

    private static bool IsWreckLootTarget(Entity? target, Character bot)
    {
        if (target == null || target.Removed || !SubmarineHelper.IsLootableWreck(target.Submarine)) return false;
        return target switch
        {
            Character corpse => corpse.IsDead && !corpse.IsOnPlayerTeam && !corpse.IsPet && GetCorpseLoot(corpse, bot).Count > 0,
            Item item => IsLooseItem(item, bot, inWreck: true) || GetContainerLoot(item, bot).Count > 0,
            _ => false
        };
    }

    // ------------------------------------------------------------------
    // LOOT OF A TARGET
    // ------------------------------------------------------------------

    /// <summary>
    /// The items to take from a target. Loose items often lie together, so all of those within reach are taken at once.
    /// </summary>
    public static List<Item> GetLootableItems(Entity target, Character bot, float reach)
    {
        if (target is Character corpse) return GetCorpseLoot(corpse, bot);

        bool inWreck = target.Submarine != null;
        if (target is Item container && !IsLooseItem(container, bot, inWreck)) return GetContainerLoot(container, bot);

        return Item.ItemList
            .Where(i => i.Submarine == target.Submarine && IsLooseItem(i, bot, inWreck) &&
                        (!inWreck || i == target || i.CurrentHull == bot.CurrentHull) &&
                        Vector2.Distance(i.WorldPosition, bot.WorldPosition) <= reach)
            .ToList();
    }

    private static List<Item> GetCorpseLoot(Character corpse, Character bot)
    {
        if (corpse.Inventory == null) return new List<Item>();

        return corpse.Inventory.GetAllItems(checkForDuplicates: true)
            .Where(item => item != null && !item.Removed && item.Condition > 0f &&
                           !IsItemIgnored(item, bot) &&
                           // E.g. a diving suit worn by a husk: it can only be worn, not carried
                           item.AllowedSlots.Contains(InvSlotType.Any) &&
                           !IsWornByHuman(corpse, item))
            .ToList();
    }

    private static List<Item> GetContainerLoot(Item container, Character bot)
    {
        if (container.ParentInventory != null || !WreckContainerTags.Any(tag => container.HasTag(tag)) || IsItemIgnored(container, bot))
        {
            return new List<Item>();
        }

        return container.GetComponents<ItemContainer>()
            .Where(component => !component.Locked)
            .SelectMany(component => component.Inventory.AllItems)
            .Where(item => !item.Removed && item.Condition > 0f && item.AllowedSlots.Contains(InvSlotType.Any) &&
                           item.IsInteractable(bot) && !item.Illegitimate && !ExplodesOnImpact(item) && !IsItemIgnored(item, bot))
            .ToList();
    }

    /// <summary>
    /// An item floating or lying outside that the bot can simply pick up and carry in its inventory.
    /// </summary>
    private static bool IsLooseItem(Item? item, Character bot, bool inWreck = false)
    {
        if (item == null || item.Removed || item.Condition <= 0f) return false;
        if (item.ParentInventory != null) return false;

        bool isInRightPlace = inWreck
            ? SubmarineHelper.IsLootableWreck(item.Submarine)
            : item.Submarine == null && item.CurrentHull == null;
        if (!isInRightPlace) return false;

        if (!item.AllowedSlots.Contains(InvSlotType.Any)) return false;
        if (!item.GetComponents<Pickable>().Any(p => p.CanBePicked)) return false;
        // Minerals and plants still attached to a wall need a tool
        if (item.GetComponents<Holdable>().Any(h => h.Attached)) return false;
        if (!item.IsInteractable(bot) || item.Illegitimate) return false;
        return !ExplodesOnImpact(item) && !IsItemIgnored(item, bot);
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

    // ------------------------------------------------------------------
    // RULES FOR SINGLE ITEMS
    // ------------------------------------------------------------------

    /// <summary>
    /// Is the item, or anything it's stored in, ignored by order or otherwise off limits for the bot?
    /// </summary>
    public static bool IsItemIgnored(Item? item, Character bot)
    {
        if (item == null || item.Removed) return true;

        // The game tags monster eggs as ignored by bots, but this order is meant to collect them: only respect the player's order
        bool isOffLimits = IsMonsterEgg(item) ? item.OrderedToBeIgnored : !item.HasAccess(bot);
        if (isOffLimits) return true;

        // Containers the bot recently failed to use, which HasAccess doesn't know about
        if (bot.AIController is HumanAIController humanAI && humanAI.IgnoredItems.Contains(item)) return true;

        return item.Container != null && IsItemIgnored(item.Container, bot);
    }

    private static bool IsMonsterEgg(Item item) => EggIdentifiers.Contains(item.Prefab.Identifier);

    /// <summary>
    /// Volatile things (nitroglycerin, eggs shot by a broodmother...) are too dangerous to bring back.
    /// The small eggs only burst outside, so they are fine once picked up.
    /// </summary>
    private static bool ExplodesOnImpact(Item item)
    {
        return !IsMonsterEgg(item) && item.GetStatusEffectsOfType(ActionType.OnImpact).Any(effect => effect.Explosions.Any());
    }

    // ------------------------------------------------------------------
    // TEXTS
    // ------------------------------------------------------------------
    public static string GetTargetDisplayName(Entity target) => target switch
    {
        Character monster => GetMonsterDisplayName(monster),
        Item item => item.Name,
        _ => "loot"
    };

    public static string GetMonsterDisplayName(Character monster)
    {
        if (!string.IsNullOrWhiteSpace(monster.DisplayName)) return monster.DisplayName;
        if (!string.IsNullOrWhiteSpace(monster.Name)) return monster.Name;
        return monster.SpeciesName.IsEmpty ? "Monster" : monster.SpeciesName.ToString();
    }

    /// <summary>
    /// E.g. "8 Alien Blood, 1 Swim Bladder".
    /// </summary>
    public static string FormatCounts(IEnumerable<string> itemNames)
    {
        return string.Join(", ", itemNames.GroupBy(name => name).Select(group => $"{group.Count()} {group.Key}"));
    }
}
