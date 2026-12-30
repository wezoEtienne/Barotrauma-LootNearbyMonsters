using System.Collections.Generic;
using System.Linq;
using Barotrauma;

namespace LootNearbyMonsters;

// Preparing: put away what isn't needed, then get a suit, oxygen, a scooter and batteries, one step at a time.
public sealed partial class AIObjectiveLootNearbyMonsters
{
    private const float DepthRefreshSeconds = 1f;
    private const int MaxFailedSuits = 3;
    private const int MinFreeSlotsForSpare = 2; // Leave room for loot

    private const int DesiredSpareOxygenTanks = 1;
    private const float FullEnoughSuitTankPercent = 75f;
    private const float MinSuitTankPercentToLeave = 35f;
    private const float GoodSpareOxygenPercent = 70f;
    private const float MinNewOxygenPercent = 40f;

    private const int DesiredSpareBatteries = 1;
    private const float GoodScooterBatteryPercent = 60f;
    private const float MinScooterBatteryPercent = 25f;
    private const float GoodSpareBatteryPercent = 50f;

    private enum GearStep
    {
        StowBelongings,
        Suit,
        SuitOxygen,
        SpareOxygen,
        Scooter,
        ScooterBattery,
        SpareBattery,
        Done
    }

    private void UpdatePreparing(float deltaTime, Submarine? mainSub)
    {
        if (mainSub == null)
        {
            FinishAndDismiss("No submarine found.");
            return;
        }

        switch (_gearStep)
        {
            case GearStep.StowBelongings:
                StowNextBelonging(deltaTime, mainSub);
                break;
            case GearStep.Suit:
                PutOnSuit(deltaTime, mainSub);
                break;
            case GearStep.SuitOxygen:
                FillSuitOxygen(deltaTime);
                break;
            case GearStep.SpareOxygen:
                TakeSpareOxygen(deltaTime);
                break;
            case GearStep.Scooter:
                TakeScooter(deltaTime);
                break;
            case GearStep.ScooterBattery:
                ChargeScooter(deltaTime);
                break;
            case GearStep.SpareBattery:
                TakeSpareBattery(deltaTime);
                break;
            case GearStep.Done:
                HeadOut();
                break;
        }
    }

    private void SetGearStep(GearStep step)
    {
        _gearStep = step;
        _currentGearTarget = null;
    }

    private void HeadOut()
    {
        ClearGoTo();
        _equipmentReady = true;
        BotStatusTracker.Speak(character, LootsWrecks
            ? "Equipment ready. Heading out to loot the wreck."
            : "Equipment ready. Heading out to loot nearby monsters.");
        SetState(BotLootState.Scanning);
    }

    /// <summary>
    /// Gives up before leaving, but still puts the gear back and takes back the belongings.
    /// </summary>
    private void AbortPreparing(string reason)
    {
        _abortReason = reason;
        _returningBecauseInventoryFull = false;
        StartStoring();
    }

    // ------------------------------------------------------------------
    // BELONGINGS
    // ------------------------------------------------------------------
    private void StowNextBelonging(float deltaTime, Submarine mainSub)
    {
        var item = EquipmentHelper.GetUnnecessaryItems(character).FirstOrDefault(i => !_failedToStoreItems.Contains(i));
        if (item == null)
        {
            ClearActiveStoreTarget();
            SetGearStep(GearStep.Suit);
            return;
        }

        var container = StoreTargetOr(item, () => StorageHelper.FindGeneralStorageContainer(character, item, mainSub, nearest: true));
        if (container == null)
        {
            _failedToStoreItems.Add(item);
            return;
        }

        bool stored = WalkAndStore(item, container, deltaTime) && item.ParentInventory == container.Inventory;
        if (!stored) return;

        bool isLoot = _lootedItems.Remove(item); // Looted inside the sub before heading out
        if (isLoot)
        {
            RecordStoredLoot(container, item);
        }
        else
        {
            Stowed.Add(item);
        }
    }

    // ------------------------------------------------------------------
    // SUIT AND OXYGEN
    // ------------------------------------------------------------------
    private void PutOnSuit(float deltaTime, Submarine mainSub)
    {
        float requiredDepth = GetRequiredDepth(mainSub);
        if (EquipmentHelper.IsSuitSuitableForDepth(EquipmentHelper.GetEquippedDivingSuit(character), requiredDepth, character))
        {
            SetGearStep(GearStep.SuitOxygen);
            return;
        }

        var suit = CurrentGearTargetOr(() => EquipmentHelper.FindBestDivingSuit(character, requiredDepth, _unreachableGear));
        if (suit == null || _failedSuits >= MaxFailedSuits)
        {
            ReportStatus("No suitable diving suit found for this depth!", speak: true, urgent: true);
            AbortPreparing("Aborting: cannot find a suitable diving suit for current depth.");
            return;
        }

        bool carried = IsInOwnSlots(suit);
        if (!carried)
        {
            ReportStatus($"Getting diving suit ({suit.Name}) for {requiredDepth:0}m depth", speak: true);
        }
        if (carried || WalkToItem(suit, deltaTime))
        {
            if (TryWearSuit(suit))
            {
                SetGearStep(GearStep.SuitOxygen);
            }
            else
            {
                MarkGearUnreachable(suit);
            }
        }
        if (_unreachableGear.Contains(suit)) _failedSuits++;
    }

    /// <summary>
    /// Looking up all targets is slow, so the depth is only refreshed now and then.
    /// </summary>
    private float GetRequiredDepth(Submarine mainSub)
    {
        if (Timing.TotalTime - _requiredDepthTime > DepthRefreshSeconds)
        {
            _requiredDepthTime = Timing.TotalTime;
            _requiredDepth = EquipmentHelper.GetRequiredDepth(character, mainSub, ModConfig.Instance.LootRangeMeters, FindTargets(mainSub));
        }
        return _requiredDepth;
    }

    /// <summary>
    /// Uses the game's own TakeItem, which makes room in the outer clothes slot first (e.g. body armor or another suit).
    /// </summary>
    private bool TryWearSuit(Item suit)
    {
        var previous = character.Inventory.GetItemInLimbSlot(InvSlotType.OuterClothes);
        if (previous == suit) return true;

        var source = suit.ParentInventory as ItemInventory;
        // TakeItem refuses to replace an item with another one of the same type, e.g. a damaged suit with an intact one
        if (previous != null && previous.Prefab.Identifier == suit.Prefab.Identifier)
        {
            previous.Drop(character);
        }

        bool worn = HumanAIController.TakeItem(suit, character.Inventory, equip: true, wear: true) &&
                    character.Inventory.GetItemInLimbSlot(InvSlotType.OuterClothes) == suit;

        // Don't leave the previous item on the floor if it fits where the suit came from
        if (previous is { Removed: false, ParentInventory: null })
        {
            source?.TryPutItem(previous, character);
        }
        return worn;
    }

    private void FillSuitOxygen(float deltaTime)
    {
        var suit = EquipmentHelper.GetEquippedDivingSuit(character);
        if (suit == null)
        {
            SetGearStep(GearStep.Suit);
            return;
        }

        var currentTank = EquipmentHelper.GetOxygenTankInSuit(suit);
        if (currentTank != null && currentTank.ConditionPercentage >= FullEnoughSuitTankPercent)
        {
            SetGearStep(GearStep.SpareOxygen);
            return;
        }

        var exclude = UnreachableGearAnd(currentTank);
        var newTank = CurrentGearTargetOr(() => EquipmentHelper.FindFresher(currentTank, minPercent =>
            minPercent >= MinNewOxygenPercent ? EquipmentHelper.FindBestOxygenTank(character, minPercent, exclude) : null));
        if (newTank == null)
        {
            if (currentTank != null && currentTank.ConditionPercentage >= MinSuitTankPercentToLeave)
            {
                ReportStatus($"Using current oxygen tank ({currentTank.ConditionPercentage:0}%)");
                SetGearStep(GearStep.SpareOxygen);
                return;
            }
            AbortPreparing("Aborting: cannot find enough oxygen tanks.");
            return;
        }

        if (FetchAndInsert(newTank, suit, currentTank, $"Getting oxygen tank ({newTank.ConditionPercentage:0}%)", deltaTime))
        {
            SetGearStep(GearStep.SpareOxygen);
        }
    }

    private void TakeSpareOxygen(float deltaTime)
    {
        var suit = EquipmentHelper.GetEquippedDivingSuit(character);
        var spares = EquipmentHelper.GetSpareOxygenTanks(character, suit);
        if (spares.Count >= DesiredSpareOxygenTanks || !HasRoomForSpare())
        {
            SetGearStep(GearStep.Scooter);
            return;
        }

        var exclude = UnreachableGearAnd([.. spares, EquipmentHelper.GetOxygenTankInSuit(suit)]);
        var spare = CurrentGearTargetOr(() =>
            EquipmentHelper.FindBestOxygenTank(character, GoodSpareOxygenPercent, exclude)
            ?? EquipmentHelper.FindBestOxygenTank(character, MinNewOxygenPercent, exclude));
        if (spare == null)
        {
            SpeakOnce("No spare oxygen tank found, proceeding carefully.");
            SetGearStep(GearStep.Scooter);
            return;
        }

        ReportStatus($"Grabbing spare oxygen tank ({spare.ConditionPercentage:0}%)");
        if (WalkToItem(spare, deltaTime))
        {
            InventoryHelper.TryPutInOwnSlots(character, spare);
            SetGearStep(GearStep.Scooter);
        }
    }

    // ------------------------------------------------------------------
    // SCOOTER AND BATTERIES
    // ------------------------------------------------------------------
    private void TakeScooter(float deltaTime)
    {
        if (EquipmentHelper.GetOwnedScooter(character) != null)
        {
            SetGearStep(GearStep.ScooterBattery);
            return;
        }

        var scooter = CurrentGearTargetOr(() => EquipmentHelper.FindBestScooter(character, _unreachableGear));
        if (scooter == null)
        {
            SpeakOnce("No scooter found, swimming instead.");
            SetGearStep(GearStep.Done);
            return;
        }

        ReportStatus("Picking up underwater scooter", speak: true);
        if (WalkToItem(scooter, deltaTime))
        {
            InventoryHelper.TryPutInOwnSlots(character, scooter);
            SetGearStep(GearStep.ScooterBattery);
        }
    }

    private void ChargeScooter(float deltaTime)
    {
        var scooter = EquipmentHelper.GetOwnedScooter(character);
        if (scooter == null)
        {
            SetGearStep(GearStep.Done);
            return;
        }

        var currentBattery = EquipmentHelper.GetBatteryInItem(scooter);
        if (currentBattery != null && currentBattery.ConditionPercentage >= GoodScooterBatteryPercent)
        {
            SetGearStep(GearStep.SpareBattery);
            return;
        }

        var exclude = UnreachableGearAnd(currentBattery);
        var newBattery = CurrentGearTargetOr(() =>
            EquipmentHelper.FindBestBattery(character, GoodScooterBatteryPercent, exclude)
            ?? EquipmentHelper.FindBestBattery(character, MinScooterBatteryPercent, exclude));
        if (newBattery == null ||
            FetchAndInsert(newBattery, scooter, currentBattery, $"Getting charged battery ({newBattery.ConditionPercentage:0}%) for scooter", deltaTime))
        {
            SetGearStep(GearStep.SpareBattery);
        }
    }

    private void TakeSpareBattery(float deltaTime)
    {
        var scooter = EquipmentHelper.GetOwnedScooter(character);
        if (scooter == null || !HasRoomForSpare())
        {
            SetGearStep(GearStep.Done);
            return;
        }

        var spares = EquipmentHelper.GetSpareBatteries(character, scooter);
        if (spares.Count >= DesiredSpareBatteries)
        {
            SetGearStep(GearStep.Done);
            return;
        }

        var exclude = UnreachableGearAnd([.. spares, EquipmentHelper.GetBatteryInItem(scooter)]);
        var spare = CurrentGearTargetOr(() => EquipmentHelper.FindBestBattery(character, GoodSpareBatteryPercent, exclude));
        if (spare == null)
        {
            SpeakOnce("No spare battery found, continuing.");
            SetGearStep(GearStep.Done);
            return;
        }

        ReportStatus($"Grabbing spare battery ({spare.ConditionPercentage:0}%)");
        if (WalkToItem(spare, deltaTime))
        {
            InventoryHelper.TryPutInOwnSlots(character, spare);
            SetGearStep(GearStep.Done);
        }
    }

    // ------------------------------------------------------------------
    // SHARED BY THE STEPS
    // ------------------------------------------------------------------
    private bool HasRoomForSpare() => InventoryHelper.CountFreeSlots(character) >= MinFreeSlotsForSpare;

    private bool IsInOwnSlots(Item item) => item.ParentInventory?.Owner == character;

    private HashSet<Item> UnreachableGearAnd(params Item?[] others)
    {
        var result = new HashSet<Item>(_unreachableGear);
        result.UnionWith(others.OfType<Item>());
        return result;
    }

    /// <summary>
    /// Fetches a tank or battery, unless the bot already carries it, and puts it in the suit or scooter. Returns true when done.
    /// </summary>
    private bool FetchAndInsert(Item newItem, Item holder, Item? oldItem, string status, float deltaTime)
    {
        if (!IsInOwnSlots(newItem))
        {
            ReportStatus(status, speak: true);
            if (!WalkToItem(newItem, deltaTime)) return false;
        }

        EquipmentHelper.SwapContained(character, newItem, holder, oldItem);
        return true;
    }
}
