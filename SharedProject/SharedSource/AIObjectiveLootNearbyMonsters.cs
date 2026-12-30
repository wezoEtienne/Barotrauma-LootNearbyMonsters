using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;

namespace LootNearbyMonsters;

public sealed class AIObjectiveLootNearbyMonsters : AIObjective
{
    public override Identifier Identifier { get; set; } = Plugin.OrderIdentifier;
    public override string DebugTag => "lootnearbymonsters";
    public override bool ForceRun => _state == BotLootState.Retreating;
    public override bool IgnoreUnsafeHulls => _state is BotLootState.MovingToTarget or BotLootState.Looting or BotLootState.Returning or BotLootState.Retreating;
    // Also while storing, or the game would drop the suit on the floor between two trips.
    // Once the order is over, the game takes the suit off by itself.
    public override bool KeepDivingGearOn => true;
    public override bool KeepDivingGearOnAlsoWhenInactive => _returningBecauseInventoryFull ||
        _state is BotLootState.MovingToTarget or BotLootState.Looting or BotLootState.Returning or BotLootState.Retreating;
    public override bool AllowAutomaticItemUnequipping => false;
    protected override bool AllowOutsideSubmarine => true;
    protected override bool AllowInFriendlySubs => true;
    protected override bool AllowInAnySub => true;
    public override bool PrioritizeIfSubObjectivesActive => false;
    public override bool AllowMultipleInstances => false;
    // Run Act() every tick alongside the go-to subobjective, so that danger monitoring never pauses while travelling.
    protected override bool ConcurrentObjectives => true;

    private const float LootDistanceDisplay = 140f;
    private const float PickupDistanceDisplay = 150f;
    private const float StoreDistanceDisplay = 150f;
    private const float MaxStuckBeforeSkipSeconds = 12f;
    private const float MaxNoNewGroundSeconds = 20f;
    private const float VisitedCellSizeDisplay = 150f;
    private const float MaxOutsideTravelSeconds = 120f;
    private const float MaxWreckTravelSeconds = 300f;
    private const int MaxFailuresPerWreck = 4;
    private const float DepthRefreshSeconds = 1f;
    private const float ProgressDistanceDisplay = 40f;
    private const float FailedWaypointRadiusDisplay = 400f;
    private const int MaxTravelFailures = 4;
    private const float ThreatDetourMinDistanceFromSubMeters = 8f;
    private const float MaxGearTravelSeconds = 40f;
    private const int MaxFailedSuits = 3;
    private const string KeptInInventory = "my inventory (couldn't store it)";
    private const int DesiredSpareOxygenTanks = 1;
    private const int DesiredSpareBatteries = 1;
    private const float GoodSpareOxygenPercent = 70f;
    private const float GoodSpareBatteryPercent = 50f;
    private const int MinFreeSlotsForSpare = 2; // Leave room for loot
    private const int MaxTripsWithoutLoot = 2;

    private readonly HashSet<Entity> _ignoredTargets = new();
    private readonly HashSet<Item> _lootedItems = new();
    private readonly HashSet<Submarine> _ignoredWrecks = new();
    private int _wreckFailures;
    private AITarget? _wreckAiTarget;
    private float _requiredDepth;
    private double _requiredDepthTime = double.MinValue;
    private readonly HashSet<Item> _unreachableGear = new();
    private readonly HashSet<Item> _failedToStoreItems = new();
    // Belongings put away to make room. Kept per character rather than per order, so that if an order
    // is cancelled the next one still gives them back.
    private static readonly ConditionalWeakTable<Character, List<Item>> StowedBelongings = new();
    private List<Item> Stowed => StowedBelongings.GetOrCreateValue(character);
    private readonly Dictionary<string, List<string>> _storedSummary = new(StringComparer.OrdinalIgnoreCase);

    private BotLootState _state = BotLootState.Scanning;
    private Entity? _currentTarget;
    private Item? _currentGearTarget;
    private int _failedSuits;
    private int _lootStoredThisTrip;
    private int _tripsWithoutLoot;
    private string _abortReason = "";
    private GearStep _gearStep = GearStep.Suit;
    private StoreStep _storeStep = StoreStep.Loot;
    private Item? _itemToStore;
    private ItemContainer? _containerToStoreIn;
    private bool _equipmentReady;
    private bool _hasEquippedGear;
    private bool _returningBecauseInventoryFull;
    private bool _returningDueToDanger;
    private string _retreatReason = "";
    private bool _completed;
    private bool _hasSpokenNoScooter;
    private bool _hasSpokenNoSpareBattery;
    private bool _hasSpokenNoSpareO2;
    private float _lastHealth;
    private float _scanTimer;
    private float _lootTimer;
    private float _targetElapsedTimer;
    private bool _targetOutsideTravelStarted;
    private Character? _retreatThreat;
    private AIObjectiveGoTo? _goTo;
    private Hull? _lastSubHull;
    private Hull? _returnHull;
    private readonly HashSet<Hull> _failedReturnHulls = new();
    private int _travelFailures;
    private Vector2 _lastProgressPos;
    private float _noProgressTimer;
    // The places the bot has been to on the way to the current target, to notice when it moves around without getting anywhere
    private readonly HashSet<Point> _visitedCells = new();
    private float _noNewGroundTimer;
    private WayPoint? _outboundWaypoint;
    private readonly HashSet<WayPoint> _failedOutboundWaypoints = new();
    private bool _orderDismissed;
    private bool _preserveStateOnReset;

    // Populated by Harmony postfix on HumanAIController.OnAttacked
    public Character? RecentAttacker { get; private set; }
    public double RecentAttackTime { get; private set; } = -999;
    public bool CanContinueOutside => _equipmentReady && character.IsProtectedFromPressure && !character.IsLowInOxygen;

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

    private enum StoreStep
    {
        Loot,
        SuitTank,
        ScooterBattery,
        SpareBatteries,
        SpareOxygen,
        Scooter,
        Belongings,
        Done
    }

    public AIObjectiveLootNearbyMonsters(
        Character character,
        AIObjectiveManager objectiveManager,
        float priorityModifier = 1f,
        Identifier option = default,
        Identifier? orderIdentifier = null)
        : base(character, objectiveManager, priorityModifier, option)
    {
        Identifier = orderIdentifier ?? Plugin.OrderIdentifier;
        // An unreachable target must not reset the whole order: failed go-tos are handled in the state updates.
        AbandonWhenCannotCompleteSubObjectives = false;
        _lastHealth = character.Health;
        BotStatusTracker.UpdateStatus(character, BotLootState.Scanning, "Scanning for loot...", speak: true);
    }

    public void NotifyAttacked(Character? attacker)
    {
        if (attacker == null || attacker == character || attacker.Removed) return;
        RecentAttacker = attacker;
        RecentAttackTime = Timing.TotalTime;
    }

    public override void OnSelected()
    {
        _preserveStateOnReset = true;
        try
        {
            base.OnSelected();
        }
        finally
        {
            _preserveStateOnReset = false;
        }

        ClearGoTo();
        _outboundWaypoint = null;
        _failedOutboundWaypoints.Clear();
        ResetProgressTracking();
    }

    protected override float GetPriority()
    {
        if (_completed) return 0f;
        Priority = AIObjectiveManager.HighestOrderPriority * PriorityModifier;
        return Priority;
    }

    protected override bool CheckObjectiveState() => _completed;

    protected override void Act(float deltaTime)
    {
        if (_completed || character.Removed || character.IsDead || character.IsIncapacitated)
        {
            return;
        }

        var mainSub = Submarine.MainSub;
        var equippedSuit = EquipmentHelper.GetEquippedDivingSuit(character);
        bool isOutside = character.CurrentHull == null || (mainSub != null && character.CurrentHull.Submarine != mainSub && !mainSub.GetConnectedSubs().Contains(character.CurrentHull.Submarine));

        if (MonsterLootHelper.IsInsideFriendlySub(character, mainSub))
        {
            _lastSubHull = character.CurrentHull;
        }

        // Safety & threat monitor runs continuously when active outside or heading to loot
        if (_state is BotLootState.MovingToTarget or BotLootState.Looting or BotLootState.Scanning or BotLootState.Preparing)
        {
            var danger = SafetyMonitor.CheckForDanger(
                character,
                equippedSuit,
                _lastHealth,
                RecentAttacker,
                RecentAttackTime,
                isOutside);

            if (danger.InDanger && isOutside)
            {
                BeginRetreat(danger.Reason, danger.IsUrgentAttack, danger.Threat);
            }
            else if (danger.InDanger && danger.IsUrgentAttack && _state == BotLootState.Preparing)
            {
                FinishAndDismiss(danger.Reason);
                return;
            }
        }

        _lastHealth = character.Health;

        // Update monster counts periodically for status UI
        _scanTimer -= deltaTime;
        if (_scanTimer <= 0f)
        {
            _scanTimer = 1.0f;
            var entry = BotStatusTracker.GetOrCreate(character);
            entry.MonstersRemaining = FindTargets(mainSub).Count;
        }

        switch (_state)
        {
            case BotLootState.Preparing:
                UpdatePreparing(deltaTime, mainSub);
                break;
            case BotLootState.Scanning:
                UpdateScanning(mainSub);
                break;
            case BotLootState.MovingToTarget:
                UpdateMovingToTarget(deltaTime, mainSub);
                break;
            case BotLootState.Looting:
                UpdateLooting(deltaTime);
                break;
            case BotLootState.Returning:
                UpdateReturning(deltaTime, mainSub, isRetreat: false);
                break;
            case BotLootState.Retreating:
                UpdateReturning(deltaTime, mainSub, isRetreat: true);
                break;
            case BotLootState.Storing:
                UpdateStoring(deltaTime, mainSub);
                break;
        }
    }

    private void SetState(BotLootState newState)
    {
        if (_state == newState) return;
        _state = newState;
        _currentGearTarget = null;
        _targetElapsedTimer = 0f;
        _targetOutsideTravelStarted = false;
        if (newState != BotLootState.Retreating) _retreatThreat = null;
        ClearGoTo();
        _returnHull = null;
        _failedReturnHulls.Clear();
        _travelFailures = 0;
        _outboundWaypoint = null;
        _failedOutboundWaypoints.Clear();
        _visitedCells.Clear();
        ResetProgressTracking();
    }

    private void ResetProgressTracking()
    {
        _lastProgressPos = character.WorldPosition;
        _noProgressTimer = 0f;
        _noNewGroundTimer = 0f;
    }

    /// <summary>
    /// The bot is stuck if it stays in place, but also if it keeps circling around the same spots, e.g. in front of
    /// an item inside a wall. The distance to the target says little: the way there may lead away from it at first.
    /// </summary>
    private bool IsStuck(float deltaTime)
    {
        if (Vector2.Distance(character.WorldPosition, _lastProgressPos) >= ProgressDistanceDisplay)
        {
            _lastProgressPos = character.WorldPosition;
            _noProgressTimer = 0f;
        }
        else
        {
            _noProgressTimer += deltaTime;
        }

        var cell = new Point(
            (int)MathF.Floor(character.WorldPosition.X / VisitedCellSizeDisplay),
            (int)MathF.Floor(character.WorldPosition.Y / VisitedCellSizeDisplay));
        if (_visitedCells.Add(cell))
        {
            _noNewGroundTimer = 0f;
        }
        else
        {
            _noNewGroundTimer += deltaTime;
        }

        return _noProgressTimer > MaxStuckBeforeSkipSeconds || _noNewGroundTimer > MaxNoNewGroundSeconds;
    }

    private void ClearGoTo()
    {
        if (_goTo == null) return;
        RemoveSubObjective(ref _goTo);
        SteeringManager.Reset();
        PathSteering.ResetPath();
    }

    private void BeginRetreat(string reason, bool urgent, Character? threat)
    {
        _retreatReason = reason;
        _returningDueToDanger = true;
        _returningBecauseInventoryFull = false;
        _currentTarget = null;
        SetState(BotLootState.Retreating);
        _retreatThreat = threat;
        BotStatusTracker.UpdateStatus(character, BotLootState.Retreating, reason, speak: true, urgent: urgent);
    }

    // ------------------------------------------------------------------
    // 1. EQUIPMENT PREPARATION
    // ------------------------------------------------------------------
    private void UpdatePreparing(float deltaTime, Submarine? mainSub)
    {
        if (mainSub == null)
        {
            FinishAndDismiss("No submarine found.");
            return;
        }

        if (Timing.TotalTime - _requiredDepthTime > DepthRefreshSeconds)
        {
            _requiredDepthTime = Timing.TotalTime;
            _requiredDepth = EquipmentHelper.GetRequiredDepthForTarget(character, mainSub, ModConfig.Instance.LootRangeMeters, FindTargets(mainSub));
        }
        float requiredDepth = _requiredDepth;
        var equippedSuit = EquipmentHelper.GetEquippedDivingSuit(character);
        var ownedScooter = EquipmentHelper.GetOwnedScooter(character);

        switch (_gearStep)
        {
            case GearStep.StowBelongings:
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
                if (WalkAndStore(item, container, deltaTime) && item.ParentInventory == container.Inventory)
                {
                    if (_lootedItems.Remove(item))
                    {
                        // Looted inside the sub before heading out
                        _lootStoredThisTrip++;
                        RecordStoredLoot(StorageHelper.GetStorageLocation(container).Format(), item.Name);
                    }
                    else
                    {
                        Stowed.Add(item);
                    }
                }
                break;
            }

            case GearStep.Suit:
            {
                if (EquipmentHelper.IsSuitSuitableForDepth(equippedSuit, requiredDepth, character))
                {
                    SetGearStep(GearStep.SuitOxygen);
                    return;
                }

                var bestSuit = CurrentGearTargetOr(() => EquipmentHelper.FindBestDivingSuit(character, mainSub, requiredDepth, _unreachableGear));
                if (bestSuit == null || _failedSuits >= MaxFailedSuits)
                {
                    BotStatusTracker.UpdateStatus(character, BotLootState.Preparing, "No suitable diving suit found for this depth!", speak: true, urgent: true);
                    AbortPreparing("Aborting: cannot find a suitable diving suit for current depth.");
                    return;
                }

                bool carried = bestSuit.ParentInventory?.Owner == character;
                if (!carried)
                {
                    BotStatusTracker.UpdateStatus(character, BotLootState.Preparing, $"Getting diving suit ({bestSuit.Name}) for {requiredDepth:0}m depth", speak: true);
                }
                if (carried || WalkToItemAndPickup(bestSuit, deltaTime))
                {
                    if (TryWearSuit(bestSuit))
                    {
                        SetGearStep(GearStep.SuitOxygen);
                    }
                    else
                    {
                        MarkGearUnreachable(bestSuit);
                    }
                }
                if (_unreachableGear.Contains(bestSuit)) _failedSuits++;
                break;
            }

            case GearStep.SuitOxygen:
            {
                if (equippedSuit == null)
                {
                    SetGearStep(GearStep.Suit);
                    return;
                }

                var suitTank = EquipmentHelper.GetOxygenTankInSuit(equippedSuit);
                if (suitTank != null && suitTank.ConditionPercentage >= 75f)
                {
                    SetGearStep(GearStep.SpareOxygen);
                    return;
                }

                var exclude = new HashSet<Item>(_unreachableGear);
                if (suitTank != null) exclude.Add(suitTank);
                var bestTank = CurrentGearTargetOr(() =>
                    EquipmentHelper.FindFresher(suitTank, min => min >= 40f ? EquipmentHelper.FindBestOxygenTank(character, min, exclude) : null));

                if (bestTank == null)
                {
                    if (suitTank != null && suitTank.ConditionPercentage >= 35f)
                    {
                        BotStatusTracker.UpdateStatus(character, BotLootState.Preparing, $"Using current oxygen tank ({suitTank.ConditionPercentage:0}%)", speak: false);
                        SetGearStep(GearStep.SpareOxygen);
                        return;
                    }
                    AbortPreparing("Aborting: cannot find enough oxygen tanks.");
                    return;
                }

                if (bestTank.ParentInventory?.Owner == character)
                {
                    InsertTankIntoSuit(bestTank, equippedSuit);
                    SetGearStep(GearStep.SpareOxygen);
                    return;
                }

                BotStatusTracker.UpdateStatus(character, BotLootState.Preparing, $"Getting oxygen tank ({bestTank.ConditionPercentage:0}%)", speak: true);
                if (WalkToItemAndPickup(bestTank, deltaTime))
                {
                    InsertTankIntoSuit(bestTank, equippedSuit);
                    SetGearStep(GearStep.SpareOxygen);
                }
                break;
            }

            case GearStep.SpareOxygen:
            {
                var spares = EquipmentHelper.GetSpareOxygenTanks(character, equippedSuit);
                if (spares.Count >= DesiredSpareOxygenTanks || MonsterLootHelper.CountFreeSlots(character) < MinFreeSlotsForSpare)
                {
                    SetGearStep(GearStep.Scooter);
                    return;
                }

                var exclude = new HashSet<Item>(spares);
                exclude.UnionWith(_unreachableGear);
                var suitTank = EquipmentHelper.GetOxygenTankInSuit(equippedSuit);
                if (suitTank != null) exclude.Add(suitTank);

                var bestSpare = CurrentGearTargetOr(() =>
                    EquipmentHelper.FindBestOxygenTank(character, minConditionPercent: GoodSpareOxygenPercent, exclude)
                    ?? EquipmentHelper.FindBestOxygenTank(character, minConditionPercent: 40f, exclude));
                if (bestSpare == null)
                {
                    if (!_hasSpokenNoSpareO2)
                    {
                        _hasSpokenNoSpareO2 = true;
                        BotStatusTracker.ForceSpeak(character, "No spare oxygen tank found, proceeding carefully.");
                    }
                    SetGearStep(GearStep.Scooter);
                    return;
                }

                BotStatusTracker.UpdateStatus(character, BotLootState.Preparing, $"Grabbing spare oxygen tank ({bestSpare.ConditionPercentage:0}%)", speak: false);
                if (WalkToItemAndPickup(bestSpare, deltaTime))
                {
                    bestSpare.ParentInventory?.RemoveItem(bestSpare);
                    character.Inventory.TryPutItem(bestSpare, character, CharacterInventory.AnySlot, createNetworkEvent: false);
                    SetGearStep(GearStep.Scooter);
                }
                break;
            }

            case GearStep.Scooter:
            {
                if (ownedScooter != null)
                {
                    SetGearStep(GearStep.ScooterBattery);
                    return;
                }

                var bestScooter = CurrentGearTargetOr(() => EquipmentHelper.FindBestScooter(character, _unreachableGear));
                if (bestScooter == null)
                {
                    if (!_hasSpokenNoScooter)
                    {
                        _hasSpokenNoScooter = true;
                        BotStatusTracker.ForceSpeak(character, "No scooter found, swimming instead.");
                    }
                    SetGearStep(GearStep.Done);
                    return;
                }

                BotStatusTracker.UpdateStatus(character, BotLootState.Preparing, "Picking up underwater scooter", speak: true);
                if (WalkToItemAndPickup(bestScooter, deltaTime))
                {
                    bestScooter.ParentInventory?.RemoveItem(bestScooter);
                    character.Inventory.TryPutItem(bestScooter, character, CharacterInventory.AnySlot, createNetworkEvent: false);
                    SetGearStep(GearStep.ScooterBattery);
                }
                break;
            }

            case GearStep.ScooterBattery:
            {
                if (ownedScooter == null)
                {
                    SetGearStep(GearStep.Done);
                    return;
                }

                var bat = EquipmentHelper.GetBatteryInItem(ownedScooter);
                if (bat != null && bat.ConditionPercentage >= 60f)
                {
                    SetGearStep(GearStep.SpareBattery);
                    return;
                }

                var exclude = new HashSet<Item>(_unreachableGear);
                if (bat != null) exclude.Add(bat);
                var bestBat = CurrentGearTargetOr(() =>
                    EquipmentHelper.FindBestBattery(character, minConditionPercent: 60f, exclude)
                    ?? EquipmentHelper.FindBestBattery(character, minConditionPercent: 25f, exclude));
                if (bestBat == null)
                {
                    SetGearStep(GearStep.SpareBattery);
                    return;
                }

                if (bestBat.ParentInventory?.Owner == character)
                {
                    InsertBatteryIntoScooter(bestBat, ownedScooter);
                    SetGearStep(GearStep.SpareBattery);
                    return;
                }

                BotStatusTracker.UpdateStatus(character, BotLootState.Preparing, $"Getting charged battery ({bestBat.ConditionPercentage:0}%) for scooter", speak: true);
                if (WalkToItemAndPickup(bestBat, deltaTime))
                {
                    InsertBatteryIntoScooter(bestBat, ownedScooter);
                    SetGearStep(GearStep.SpareBattery);
                }
                break;
            }

            case GearStep.SpareBattery:
            {
                if (ownedScooter == null || MonsterLootHelper.CountFreeSlots(character) < MinFreeSlotsForSpare)
                {
                    SetGearStep(GearStep.Done);
                    return;
                }

                var spares = EquipmentHelper.GetSpareBatteries(character, ownedScooter);
                if (spares.Count >= DesiredSpareBatteries)
                {
                    SetGearStep(GearStep.Done);
                    return;
                }

                var exclude = new HashSet<Item>(spares);
                exclude.UnionWith(_unreachableGear);
                var currentBat = EquipmentHelper.GetBatteryInItem(ownedScooter);
                if (currentBat != null) exclude.Add(currentBat);

                var bestSpare = CurrentGearTargetOr(() => EquipmentHelper.FindBestBattery(character, minConditionPercent: GoodSpareBatteryPercent, exclude));
                if (bestSpare == null)
                {
                    if (!_hasSpokenNoSpareBattery)
                    {
                        _hasSpokenNoSpareBattery = true;
                        BotStatusTracker.ForceSpeak(character, "No spare battery found, continuing.");
                    }
                    SetGearStep(GearStep.Done);
                    return;
                }

                BotStatusTracker.UpdateStatus(character, BotLootState.Preparing, $"Grabbing spare battery ({bestSpare.ConditionPercentage:0}%)", speak: false);
                if (WalkToItemAndPickup(bestSpare, deltaTime))
                {
                    bestSpare.ParentInventory?.RemoveItem(bestSpare);
                    character.Inventory.TryPutItem(bestSpare, character, CharacterInventory.AnySlot, createNetworkEvent: false);
                    SetGearStep(GearStep.Done);
                }
                break;
            }

            case GearStep.Done:
                ClearGoTo();
                _equipmentReady = true;
                BotStatusTracker.ForceSpeak(character, LootsWrecks
                    ? "Equipment ready. Heading out to loot the wreck."
                    : "Equipment ready. Heading out to loot nearby monsters.");
                SetState(BotLootState.Scanning);
                break;
        }
    }

    private void SetGearStep(GearStep step)
    {
        _gearStep = step;
        _currentGearTarget = null;
    }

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

    private void MarkGearUnreachable(Item item)
    {
        _unreachableGear.Add(item);
        _currentGearTarget = null;
        ClearGoTo();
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

    private bool WalkToItemAndPickup(Item targetItem, float deltaTime)
    {
        if (_currentGearTarget != targetItem)
        {
            _currentGearTarget = targetItem;
            _targetElapsedTimer = 0f;
            ClearGoTo();
        }

        _targetElapsedTimer += deltaTime;

        float dist = Vector2.Distance(character.WorldPosition, targetItem.WorldPosition);
        if (dist <= PickupDistanceDisplay)
        {
            ClearGoTo();
            return true;
        }

        // The go-to abandons itself when there has been no path for a few seconds
        bool noPath = _goTo?.Target == targetItem && _goTo.Abandon;
        if (noPath || _targetElapsedTimer > MaxGearTravelSeconds)
        {
            MarkGearUnreachable(targetItem);
            return false;
        }

        EnsureGoTo(targetItem, allowOutside: false);
        return false;
    }

    private void InsertTankIntoSuit(Item newTank, Item suit) =>
        SwapContained(newTank, suit, EquipmentHelper.GetOxygenTankInSuit(suit));

    private void InsertBatteryIntoScooter(Item newBattery, Item scooter) =>
        SwapContained(newBattery, scooter, EquipmentHelper.GetBatteryInItem(scooter));

    /// <summary>
    /// Puts the new item in the holder. The old one goes to the bot's inventory, or where the new one was if there is no room.
    /// </summary>
    private void SwapContained(Item newItem, Item holder, Item? oldItem)
    {
        if (holder.OwnInventory == null) return;
        var source = newItem.ParentInventory;
        bool dropped = false;
        if (oldItem != null && !character.Inventory.TryPutItem(oldItem, character, CharacterInventory.AnySlot))
        {
            oldItem.Drop(character);
            dropped = true;
        }
        if (!holder.OwnInventory.TryPutItem(newItem, character))
        {
            if (oldItem != null) holder.OwnInventory.TryPutItem(oldItem, character);
        }
        else if (dropped)
        {
            source?.TryPutItem(oldItem, character);
        }
    }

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
                         !_failedOutboundWaypoints.Any(failed => Vector2.Distance(failed.WorldPosition, wp.WorldPosition) < FailedWaypointRadiusDisplay))
            .OrderBy(wp => Vector2.DistanceSquared(targetWorldPos, wp.WorldPosition))
            .FirstOrDefault();
    }

    // ------------------------------------------------------------------
    // 2. SCANNING FOR MONSTERS
    // ------------------------------------------------------------------
    private bool LootsWrecks => Identifier == Plugin.WreckOrderIdentifier;

    private List<Entity> FindTargets(Submarine? mainSub)
    {
        float range = ModConfig.Instance.LootRangeMeters;
        if (!LootsWrecks) return MonsterLootHelper.FindLootTargetsInRange(mainSub, range, _ignoredTargets, character);

        var wrecks = MonsterLootHelper.FindWrecksInRange(mainSub, range).Where(w => !_ignoredWrecks.Contains(w)).ToList();
        return MonsterLootHelper.FindWreckLoot(wrecks, _ignoredTargets, character);
    }

    private static string DescribeNoWreckLoot(Submarine? mainSub, float range)
    {
        var wrecks = MonsterLootHelper.FindWrecksInRange(mainSub, range);
        if (wrecks.Count == 0) return $"No wreck found within {range:0}m.";
        return wrecks.Any(MonsterLootHelper.IsThalamusAlive)
            ? "I'm not going in there: there is a living thalamus in the wreck."
            : "There is nothing left to loot in the wreck.";
    }

    private void UpdateScanning(Submarine? mainSub)
    {
        var range = ModConfig.Instance.LootRangeMeters;
        var candidates = FindTargets(mainSub);
        var entry = BotStatusTracker.GetOrCreate(character);
        entry.MonstersRemaining = candidates.Count;

        if (candidates.Count == 0)
        {
            // If we never equipped gear or looted anything yet, finish immediately without touching equipment!
            if (!_equipmentReady && !_hasEquippedGear && _lootedItems.Count == 0 && Stowed.Count == 0)
            {
                FinishAndDismiss(LootsWrecks ? DescribeNoWreckLoot(mainSub, range) : $"No dead monsters with loot or loose items found within {range:0}m.");
                return;
            }

            FinishLooting(mainSub);
            return;
        }

        // Check if inventory has room
        if (!MonsterLootHelper.HasRoomForLoot(character))
        {
            _returningBecauseInventoryFull = true;
            SetState(BotLootState.Returning);
            BotStatusTracker.UpdateStatus(character, BotLootState.Returning, "Inventory full! Returning to sub to drop off loot.", speak: true);
            return;
        }

        // Equip diving gear ONLY after confirming there is actually a target that needs going outside (or hull is unsafe)!
        bool anyTargetOutside = candidates.Any(c => !MonsterLootHelper.IsInsideFriendlySub(c, mainSub));
        bool botUnsafe = !StorageHelper.IsSafeToRemoveSuit(character);
        if (!_equipmentReady && (anyTargetOutside || botUnsafe))
        {
            _hasEquippedGear = true;
            SetGearStep(GearStep.StowBelongings);
            SetState(BotLootState.Preparing);
            BotStatusTracker.UpdateStatus(
                character,
                BotLootState.Preparing,
                $"Found {candidates.Count} thing(s) to loot. Preparing equipment.",
                speak: true);
            return;
        }

        var nearest = candidates
            .OrderBy(c => Vector2.DistanceSquared(character.WorldPosition, c.WorldPosition))
            .FirstOrDefault();
        if (nearest == null)
        {
            return;
        }

        _currentTarget = nearest;
        _targetElapsedTimer = 0f;
        ResetProgressTracking();

        float distMeters = MonsterLootHelper.DisplayToMeters(Vector2.Distance(character.WorldPosition, nearest.WorldPosition));
        string name = MonsterLootHelper.GetTargetDisplayName(nearest);
        SetState(BotLootState.MovingToTarget);
        BotStatusTracker.UpdateStatus(character, BotLootState.MovingToTarget, $"Heading to loot {name} ({distMeters:0}m)", speak: false);
    }

    /// <summary>
    /// Nothing left to loot: go home, or straight to storing when already there. The result of the last target is said in
    /// the same message, because a second one right after it would be skipped.
    /// </summary>
    private void FinishLooting(Submarine? mainSub, string lastResult = "")
    {
        _returningBecauseInventoryFull = false;
        string done = _ignoredTargets.Count > 0 || _ignoredWrecks.Count > 0
            ? "Nothing else I can loot!"
            : "Everything in range looted!";
        if (lastResult != "") done = $"{lastResult} {done}";

        if (character.CurrentHull != null && (mainSub == null || character.CurrentHull.Submarine == mainSub))
        {
            SetState(BotLootState.Storing);
            _storeStep = StoreStep.Loot;
            BotStatusTracker.SpeakResult(character, $"{done} Storing gear and loot.");
        }
        else
        {
            SetState(BotLootState.Returning);
            BotStatusTracker.SpeakResult(character, $"{done} Returning to sub.");
        }
    }

    // ------------------------------------------------------------------
    // 3. MOVING TO TARGET (SUB + AIRLOCKS + CAVES + SCOOTER)
    // ------------------------------------------------------------------
    private void UpdateMovingToTarget(float deltaTime, Submarine? mainSub)
    {
        if (_currentTarget == null || _currentTarget.Removed || !MonsterLootHelper.IsLootTarget(_currentTarget, character, LootsWrecks))
        {
            _currentTarget = null;
            SetState(BotLootState.Scanning);
            return;
        }

        float distDisplay = Vector2.Distance(character.WorldPosition, _currentTarget.WorldPosition);
        float distMeters = MonsterLootHelper.DisplayToMeters(distDisplay);
        string targetName = MonsterLootHelper.GetTargetDisplayName(_currentTarget);

        bool targetInsideSub = MonsterLootHelper.IsInsideFriendlySub(_currentTarget, mainSub);
        bool botInsideSub = MonsterLootHelper.IsInsideFriendlySub(character, mainSub);

        // Going from one sub or wreck to another, or outside, means leaving the current one first
        var botSub = character.CurrentHull?.Submarine;
        var targetSub = _currentTarget.Submarine;
        bool targetInWreck = MonsterLootHelper.IsWreck(targetSub);
        bool mustExit = botSub != null && (targetSub == null || !botSub.GetConnectedSubs().Contains(targetSub));

        if (targetInsideSub)
        {
            _targetElapsedTimer += deltaTime;
        }
        else if (!botInsideSub)
        {
            if (!_targetOutsideTravelStarted)
            {
                _targetElapsedTimer = 0f;
                _targetOutsideTravelStarted = true;
            }
            _targetElapsedTimer += deltaTime;
        }

        bool inReach = distDisplay <= LootDistanceDisplay && (!botInsideSub || targetInsideSub);
        if (targetInWreck)
        {
            // Not through walls and floors: be in the same room, or let the game decide that it can be interacted with
            var targetHull = (_currentTarget as Character)?.CurrentHull ?? (_currentTarget as Item)?.CurrentHull;
            inReach = botSub == targetSub &&
                      (inReach && character.CurrentHull == targetHull || _goTo is { IsCompleted: true } && _goTo.Target == _currentTarget);
        }
        if (inReach)
        {
            ClearGoTo();
            _lootTimer = 0f;
            SetState(BotLootState.Looting);
            BotStatusTracker.UpdateStatus(character, BotLootState.Looting, $"Looting {targetName}...", speak: false);
            return;
        }

        // Only track progress outside: inside the bot may have to wait for doors and airlocks
        bool stuck = false;
        if (botInsideSub)
        {
            ResetProgressTracking();
        }
        else
        {
            stuck = IsStuck(deltaTime);
        }

        // Skip target if stuck too long, taking unreasonably long, or if there is no path
        if (stuck || _travelFailures >= MaxTravelFailures ||
            ((targetInsideSub || _targetOutsideTravelStarted) && _targetElapsedTimer > (targetInWreck ? MaxWreckTravelSeconds : MaxOutsideTravelSeconds)))
        {
            _ignoredTargets.Add(_currentTarget);
            if (LootsWrecks && targetSub != null && ++_wreckFailures >= MaxFailuresPerWreck)
            {
                // Probably all behind the same blocked door
                _wreckFailures = 0;
                _ignoredWrecks.Add(targetSub);
                BotStatusTracker.SpeakResult(character, "I can't get to the rest of the loot in this wreck.");
            }
            else
            {
                BotStatusTracker.ForceSpeak(character, $"Cannot reach {targetName}, skipping to the next target.");
            }
            _currentTarget = null;
            SetState(BotLootState.Scanning);
            return;
        }

        string moveMsg = (botInsideSub && !targetInsideSub)
            ? $"Exiting sub via airlock to loot {targetName} ({distMeters:0}m)"
            : $"Heading to loot {targetName} ({distMeters:0}m)";

        BotStatusTracker.UpdateStatus(character, BotLootState.MovingToTarget, moveMsg, speak: false);

        if (_goTo != null && (_goTo.Abandon || _goTo.IsCompleted))
        {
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

        // Leave the sub on the side of the target first, then head for the target itself
        if (_outboundWaypoint?.Removed == true || (!mustExit && (targetInsideSub || botSub != null)))
        {
            _outboundWaypoint = null;
        }
        else if (mustExit)
        {
            _outboundWaypoint ??= FindOutboundWaypoint(botSub!, _currentTarget.WorldPosition);
        }

        EnsureGoTo((ISpatialEntity?)_outboundWaypoint ?? _currentTarget, allowOutside: !botInsideSub || !targetInsideSub);
        if (_outboundWaypoint == null && targetInWreck) SelectWreckTarget(_currentTarget);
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

    // ------------------------------------------------------------------
    // 4. LOOTING TARGET
    // ------------------------------------------------------------------
    private void UpdateLooting(float deltaTime)
    {
        if (_currentTarget == null || _currentTarget.Removed)
        {
            SetState(BotLootState.Scanning);
            return;
        }

        var scooter = EquipmentHelper.GetOwnedScooter(character);
        EquipmentHelper.UnequipScooter(character, scooter);

        _lootTimer += deltaTime;
        if (_lootTimer < 0.45f)
        {
            SteeringManager.Reset();
            return;
        }

        string name = MonsterLootHelper.GetTargetDisplayName(_currentTarget);
        var items = MonsterLootHelper.GetLootableItems(_currentTarget, character, LootDistanceDisplay);
        var taken = new List<string>();
        bool leftSomething = false;

        foreach (var item in items)
        {
            if (MonsterLootHelper.TryTakeLoot(character, item))
            {
                _lootedItems.Add(item);
                taken.Add(item.Name);
            }
            else
            {
                leftSomething = true;
            }
        }

        _wreckFailures = 0;
        bool isLooseItem = _currentTarget is Item targetItem && items.Contains(targetItem);
        string source = isLooseItem ? "" : $" from {name}";
        string result = taken.Count > 0
            ? $"Looted {MonsterLootHelper.FormatCounts(taken)}{source}."
            : ""; // Nothing worth saying

        if (leftSomething)
        {
            // Going back makes room by dropping off loot and used tanks and batteries
            if (_lootedItems.Count > 0 || !MonsterLootHelper.HasRoomForLoot(character))
            {
                BotStatusTracker.SpeakResult(character, $"{(taken.Count > 0 ? result + " " : "")}Inventory full! Returning to sub to drop off.");
                _returningBecauseInventoryFull = true;
                SetState(BotLootState.Returning);
                return;
            }
            _ignoredTargets.Add(_currentTarget);
            result = $"No room in my inventory for the loot, skipping {name}.";
        }
        else if (_currentTarget is Character monster)
        {
            monster.MarkedAsLooted ??= new HashSet<Identifier>();
            monster.MarkedAsLooted.Add(Plugin.OrderIdentifier);
            BotStatusTracker.GetOrCreate(character).MonstersLooted++;
        }

        _currentTarget = null;
        var mainSub = Submarine.MainSub;
        if (!MonsterLootHelper.IsInsideFriendlySub(character, mainSub) && FindTargets(mainSub).Count == 0)
        {
            FinishLooting(mainSub, result);
            return;
        }

        if (result != "") BotStatusTracker.SpeakResult(character, result);
        SetState(BotLootState.Scanning);
    }

    // ------------------------------------------------------------------
    // 5. RETURNING / RETREATING TO SUB
    // ------------------------------------------------------------------
    private void UpdateReturning(float deltaTime, Submarine? mainSub, bool isRetreat)
    {
        if (mainSub == null)
        {
            FinishAndDismiss("Cannot locate submarine.");
            return;
        }

        var state = isRetreat ? BotLootState.Retreating : BotLootState.Returning;
        bool insideSub = MonsterLootHelper.IsInsideFriendlySub(character, mainSub);

        if (insideSub)
        {
            ClearGoTo();
            var scooter = EquipmentHelper.GetOwnedScooter(character);
            EquipmentHelper.UnequipScooter(character, scooter);

            string storingMsg = isRetreat
                ? $"Back safely inside sub ({_retreatReason}). Storing items."
                : _returningBecauseInventoryFull
                    ? "Back inside sub. Dropping off loot before continuing."
                    : "Back inside sub. Storing equipment and loot.";
            SetState(BotLootState.Storing);
            _storeStep = StoreStep.Loot;
            BotStatusTracker.UpdateStatus(character, BotLootState.Storing, storingMsg, speak: true);
            return;
        }

        // Get out of the wreck first: its waypoints aren't linked to those of the sub
        if (character.CurrentHull?.Submarine is { } currentSub)
        {
            if (_goTo != null && _goTo.Target == _outboundWaypoint && (_goTo.Abandon || _goTo.IsCompleted))
            {
                if (_outboundWaypoint != null) _failedOutboundWaypoints.Add(_outboundWaypoint);
                _outboundWaypoint = null;
                ClearGoTo();
            }
            _outboundWaypoint ??= FindOutboundWaypoint(currentSub, mainSub.WorldPosition);
            if (_outboundWaypoint != null)
            {
                BotStatusTracker.UpdateStatus(character, state, isRetreat ? $"{_retreatReason} (leaving the wreck)" : "Leaving the wreck", speak: false);
                EnsureGoTo(_outboundWaypoint, allowOutside: true);
                return;
            }
            // All exits failed once: try them again
            _failedOutboundWaypoints.Clear();
        }
        else if (_outboundWaypoint != null)
        {
            _outboundWaypoint = null;
            ClearGoTo();
        }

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
            return;
        }

        float distMeters = MonsterLootHelper.DisplayToMeters(Vector2.Distance(character.WorldPosition, _returnHull.WorldPosition));
        string msg = isRetreat
            ? $"{_retreatReason} ({distMeters:0}m to sub)"
            : $"Returning to sub ({distMeters:0}m)";
        BotStatusTracker.UpdateStatus(character, state, msg, speak: false);

        // Target a hull rather than a waypoint: only entities with an AITarget make HumanAIController path around the sub.
        EnsureGoTo(_returnHull, allowOutside: true);

        float distanceToSubMeters = MonsterLootHelper.DisplayToMeters(MonsterLootHelper.GetDistanceFromSubDisplay(character.WorldPosition, mainSub));
        if (isRetreat && character.CurrentHull == null && distanceToSubMeters > ThreatDetourMinDistanceFromSubMeters)
        {
            SteerAwayFromThreat(deltaTime, _returnHull.WorldPosition);
        }
    }

    /// <summary>
    /// The hull the bot left the sub through is known to be reachable, so prefer that one; otherwise the closest.
    /// </summary>
    private Hull? FindReturnHull(Submarine mainSub)
    {
        var candidates = mainSub.GetHulls(alsoFromConnectedSubs: true).Where(h => !h.Removed && !_failedReturnHulls.Contains(h)).ToList();
        if (_lastSubHull != null && candidates.Contains(_lastSubHull)) return _lastSubHull;
        return candidates.OrderBy(h => Vector2.DistanceSquared(character.WorldPosition, h.WorldPosition)).FirstOrDefault();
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
        var scooter = EquipmentHelper.GetOwnedScooter(character);
        bool usingScooter = scooter != null && character.HasEquippedItem(scooter, InvSlotType.RightHand | InvSlotType.LeftHand);
        if (usingScooter)
        {
            // The scooter pulls towards the cursor
            character.CursorPosition += lateral * Vector2.Distance(character.CursorPosition, character.Position);
        }
        SteeringManager.SteeringManual(deltaTime, lateral * (usingScooter || SteeringManager == PathSteering ? 1f : 10f));
    }

    // ------------------------------------------------------------------
    // 6. STORING EQUIPMENT AND LOOT
    // ------------------------------------------------------------------
    private void UpdateStoring(float deltaTime, Submarine? mainSub)
    {
        if (mainSub == null)
        {
            FinishAndDismiss("Cannot locate submarine for storage.");
            return;
        }

        var equippedSuit = EquipmentHelper.GetEquippedDivingSuit(character);
        var scooter = EquipmentHelper.GetOwnedScooter(character);

        switch (_storeStep)
        {
            case StoreStep.Loot:
            {
                _lootedItems.RemoveWhere(i => !MonsterLootHelper.IsCarryingLoot(character, i));
                var nextLoot = _lootedItems.FirstOrDefault();
                if (nextLoot == null)
                {
                    _storeStep = StoreStep.SuitTank;
                    ClearActiveStoreTarget();
                    return;
                }

                var targetContainer = StoreTargetOr(nextLoot, () => StorageHelper.FindLootContainer(character, nextLoot, mainSub));
                if (targetContainer == null)
                {
                    _lootedItems.Remove(nextLoot);
                    RecordStoredLoot(KeptInInventory, nextLoot.Name);
                    return;
                }

                if (WalkAndStore(nextLoot, targetContainer, deltaTime))
                {
                    // Only the loot goes in the final summary, not the borrowed gear
                    bool stored = nextLoot.ParentInventory == targetContainer.Inventory;
                    if (stored) _lootStoredThisTrip++;
                    RecordStoredLoot(stored ? StorageHelper.GetStorageLocation(targetContainer).Format() : KeptInInventory, nextLoot.Name);
                    _lootedItems.Remove(nextLoot);
                }
                break;
            }

            // Leave the suit and the scooter ready for the next trip. The used tank and battery are
            // then among the spares, which go to a refiller and a charger.
            case StoreStep.SuitTank:
            {
                var tank = EquipmentHelper.GetOxygenTankInSuit(equippedSuit);
                if (UpdateReplacement(equippedSuit, tank, "oxygen tank", EquipmentHelper.FindBestOxygenTank, deltaTime))
                {
                    _storeStep = StoreStep.ScooterBattery;
                    _currentGearTarget = null;
                    ClearActiveStoreTarget();
                }
                break;
            }

            case StoreStep.ScooterBattery:
            {
                var battery = EquipmentHelper.GetBatteryInItem(scooter);
                if (UpdateReplacement(scooter, battery, "battery", EquipmentHelper.FindBestBattery, deltaTime))
                {
                    _storeStep = StoreStep.SpareBatteries;
                    _currentGearTarget = null;
                    ClearActiveStoreTarget();
                }
                break;
            }

            case StoreStep.SpareBatteries:
            {
                var nextBat = EquipmentHelper.GetSparesToStore(
                        EquipmentHelper.GetSpareBatteries(character, scooter),
                        scooter != null && _returningBecauseInventoryFull, GoodSpareBatteryPercent)
                    .FirstOrDefault(i => !_failedToStoreItems.Contains(i));
                if (nextBat == null)
                {
                    _storeStep = StoreStep.SpareOxygen;
                    ClearActiveStoreTarget();
                    return;
                }

                var targetContainer = StoreTargetOr(nextBat, () => StorageHelper.FindBatteryContainer(character, nextBat, mainSub));
                if (targetContainer == null)
                {
                    _failedToStoreItems.Add(nextBat);
                    _storeStep = StoreStep.SpareOxygen;
                    ClearActiveStoreTarget();
                    return;
                }

                WalkAndStore(nextBat, targetContainer, deltaTime);
                break;
            }

            case StoreStep.SpareOxygen:
            {
                var nextTank = EquipmentHelper.GetSparesToStore(
                        EquipmentHelper.GetSpareOxygenTanks(character, equippedSuit, includeEmpty: true),
                        _returningBecauseInventoryFull, GoodSpareOxygenPercent)
                    .FirstOrDefault(i => !_failedToStoreItems.Contains(i));
                if (nextTank == null)
                {
                    FinishStoringSpares();
                    return;
                }

                var targetContainer = StoreTargetOr(nextTank, () => StorageHelper.FindOxygenTankContainer(character, nextTank, mainSub));
                if (targetContainer == null)
                {
                    _failedToStoreItems.Add(nextTank);
                    FinishStoringSpares();
                    return;
                }

                WalkAndStore(nextTank, targetContainer, deltaTime);
                break;
            }

            case StoreStep.Scooter:
            {
                if (scooter == null || _failedToStoreItems.Contains(scooter))
                {
                    _storeStep = StoreStep.Belongings;
                    ClearActiveStoreTarget();
                    return;
                }

                EquipmentHelper.UnequipScooter(character, scooter);
                var targetContainer = StoreTargetOr(scooter, () => StorageHelper.FindScooterContainer(character, scooter, mainSub));
                if (targetContainer == null)
                {
                    _failedToStoreItems.Add(scooter);
                    _storeStep = StoreStep.Belongings;
                    ClearActiveStoreTarget();
                    return;
                }

                WalkAndStore(scooter, targetContainer, deltaTime);
                break;
            }

            case StoreStep.Belongings:
            {
                // Someone else may have taken them in the meantime
                Stowed.RemoveAll(i => i.Removed || i.GetRootInventoryOwner() is Character);
                var item = Stowed.Contains(_currentGearTarget!)
                    ? _currentGearTarget
                    : Stowed.OrderBy(i => Vector2.DistanceSquared(i.WorldPosition, character.WorldPosition)).FirstOrDefault();
                if (item == null)
                {
                    _currentGearTarget = null;
                    ClearActiveStoreTarget();
                    _storeStep = StoreStep.Done;
                    return;
                }

                BotStatusTracker.UpdateStatus(character, BotLootState.Storing, $"Taking back {item.Name}", speak: false);
                bool reached = WalkToItemAndPickup(item, deltaTime);
                if (!reached && !_unreachableGear.Contains(item)) return;

                if (!reached || !character.Inventory.TryPutItem(item, character, CharacterInventory.AnySlot))
                {
                    BotStatusTracker.SpeakResult(character, $"I couldn't take back my {item.Name}.");
                }
                Stowed.Remove(item);
                _currentGearTarget = null;
                break;
            }

            case StoreStep.Done:
            {
                var summaryParts = _storedSummary.Select(kv =>
                {
                    return $"{MonsterLootHelper.FormatCounts(kv.Value)} in {kv.Key}";
                }).ToList();

                string prefix = _returningDueToDanger
                    ? $"Retreated safely ({_retreatReason})."
                    : _abortReason != ""
                        ? _abortReason
                        : "Done!";

                string finalMsg = summaryParts.Count > 0
                    ? $"{prefix} Looted {string.Join("; ", summaryParts)}."
                    : $"{prefix} Nothing was looted.";

                FinishAndDismiss(finalMsg);
                break;
            }
        }
    }

    /// <summary>
    /// After a drop-off, head out again for the rest of the loot. Otherwise put away the scooter too.
    /// </summary>
    private void FinishStoringSpares()
    {
        ClearActiveStoreTarget();
        if (_returningBecauseInventoryFull && !_returningDueToDanger)
        {
            _returningBecauseInventoryFull = false;
            _tripsWithoutLoot = _lootStoredThisTrip > 0 ? 0 : _tripsWithoutLoot + 1;
            _lootStoredThisTrip = 0;

            // Don't go back and forth forever if something else fills the inventory
            if (MonsterLootHelper.HasRoomForLoot(character) && _tripsWithoutLoot < MaxTripsWithoutLoot)
            {
                BotStatusTracker.ForceSpeak(character, "Loot stored! Heading back out for the rest.");
                SetState(BotLootState.Preparing);
                SetGearStep(GearStep.SuitOxygen);
                return;
            }
            bool couldNotStore = _storedSummary.ContainsKey(KeptInInventory) ||
                                 _failedToStoreItems.Any(i => MonsterLootHelper.IsCarryingLoot(character, i));
            _abortReason = couldNotStore
                ? "Stopped early: no storage space left on the sub for what I'm carrying."
                : "Stopped early: my own gear leaves no room for loot.";
            // Not going out again after all: also put away the spares that were kept for the next trip
            _storeStep = StoreStep.SpareBatteries;
            return;
        }
        _storeStep = StoreStep.Scooter;
    }

    /// <summary>
    /// Fetches a fresher tank or battery and puts it in the holder. Returns true when there is nothing (more) to do.
    /// </summary>
    private bool UpdateReplacement(Item? holder, Item? current, string label, Func<Character, float, ISet<Item>?, Item?> findBest, float deltaTime)
    {
        if (holder == null) return true;

        var exclude = new HashSet<Item>(_unreachableGear);
        if (current != null) exclude.Add(current);
        var fresh = CurrentGearTargetOr(() => EquipmentHelper.FindFresher(current, min => findBest(character, min, exclude)));
        if (fresh == null) return true;

        BotStatusTracker.UpdateStatus(character, BotLootState.Storing, $"Getting a fresh {label} for {holder.Name}", speak: false);
        bool carried = fresh.GetRootInventoryOwner() == character;
        if (!carried && !WalkToItemAndPickup(fresh, deltaTime)) return false;

        SwapContained(fresh, holder, current);
        return true;
    }

    /// <summary>
    /// Stick to the container the bot is already heading for, for the same reason as <see cref="CurrentGearTargetOr"/>.
    /// </summary>
    private ItemContainer? StoreTargetOr(Item item, Func<ItemContainer?> find)
    {
        var current = _containerToStoreIn;
        bool usable = _itemToStore == item && current != null && !current.Item.Removed && !current.Locked &&
                      !current.IsFull && current.CanBeContained(item);
        return usable ? current : find();
    }

    /// <summary>
    /// Gives up before leaving, but still puts the gear back and takes back the belongings.
    /// </summary>
    private void AbortPreparing(string reason)
    {
        _abortReason = reason;
        _returningBecauseInventoryFull = false;
        SetState(BotLootState.Storing);
        _storeStep = StoreStep.Loot;
    }

    private void ClearActiveStoreTarget()
    {
        _itemToStore = null;
        _containerToStoreIn = null;
        ClearGoTo();
    }

    private bool WalkAndStore(Item item, ItemContainer container, float deltaTime)
    {
        if (_itemToStore != item || _containerToStoreIn != container)
        {
            _itemToStore = item;
            _containerToStoreIn = container;
            _targetElapsedTimer = 0f;
            ClearGoTo();
        }

        _targetElapsedTimer += deltaTime;

        var loc = StorageHelper.GetStorageLocation(container);
        float dist = Vector2.Distance(character.WorldPosition, container.Item.WorldPosition);
        BotStatusTracker.UpdateStatus(character, BotLootState.Storing, $"Storing {item.Name} in {loc.Format()}", speak: false);

        if (dist <= StoreDistanceDisplay || _targetElapsedTimer > 20f)
        {
            bool ok = StorageHelper.TryTransferItemToContainer(character, item, container);
            if (!ok)
            {
                _failedToStoreItems.Add(item);
            }
            ClearActiveStoreTarget();
            return true;
        }

        EnsureGoTo(container.Item, allowOutside: false);
        return false;
    }

    private void RecordStoredLoot(string location, string itemName)
    {
        if (!_storedSummary.TryGetValue(location, out var list))
        {
            list = new List<string>();
            _storedSummary[location] = list;
        }
        list.Add(itemName);
    }

    // ------------------------------------------------------------------
    // 7. COMPLETE & DISABLE/PAUSE ORDER
    // ------------------------------------------------------------------
    private void FinishAndDismiss(string message)
    {
        _completed = true;
        IsCompleted = true;
        ClearGoTo();
        _outboundWaypoint = null;
        _failedOutboundWaypoints.Clear();

        BotStatusTracker.UpdateStatus(character, BotLootState.Completed, message, speak: true, urgent: true);

        if (!_orderDismissed)
        {
            _orderDismissed = true;
            try
            {
                var currentOrder = character.CurrentOrders.FirstOrDefault(o => o.Identifier == Identifier);
                if (currentOrder != null)
                {
                    var dismissal = currentOrder.GetDismissal();
                    if (dismissal != null)
                    {
                        character.SetOrder(dismissal, isNewOrder: true, speak: false, force: true);
                    }
                }
            }
            catch (Exception ex)
            {
                Plugin.DebugConsole.NewMessage($"[LootNearbyMonsters] Failed to dismiss order: {ex.Message}", Color.Orange);
            }
        }
    }

    public override void Reset()
    {
        base.Reset();
        if (_preserveStateOnReset) return;

        _completed = false;
        _orderDismissed = false;
        _state = BotLootState.Scanning;
        _equipmentReady = false;
        _hasEquippedGear = false;
        SetGearStep(GearStep.Suit);
        _storeStep = StoreStep.Loot;
        _currentTarget = null;
        _currentGearTarget = null;
        _returningBecauseInventoryFull = false;
        _returningDueToDanger = false;
        _retreatReason = "";
        _retreatThreat = null;
        _targetOutsideTravelStarted = false;
        _lastSubHull = null;
        _ignoredTargets.Clear();
        _ignoredWrecks.Clear();
        _wreckFailures = 0;
        _requiredDepthTime = double.MinValue;
        _unreachableGear.Clear();
        _failedSuits = 0;
        _lootStoredThisTrip = 0;
        _tripsWithoutLoot = 0;
        _abortReason = "";
        _failedToStoreItems.Clear();
        _storedSummary.Clear();
        ClearGoTo();
        _returnHull = null;
        _failedReturnHulls.Clear();
        _travelFailures = 0;
        _outboundWaypoint = null;
        _failedOutboundWaypoints.Clear();
    }
}
