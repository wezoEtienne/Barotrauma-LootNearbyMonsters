using System;
using System.Collections.Generic;
using System.Linq;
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
    public override bool KeepDivingGearOn => _state is not BotLootState.Storing and not BotLootState.Completed;
    public override bool KeepDivingGearOnAlsoWhenInactive => _state is BotLootState.MovingToTarget or BotLootState.Looting or BotLootState.Returning or BotLootState.Retreating;
    public override bool AllowAutomaticItemUnequipping => false;
    protected override bool AllowOutsideSubmarine => true;
    protected override bool AllowInFriendlySubs => true;
    protected override bool AllowInAnySub => true;
    public override bool PrioritizeIfSubObjectivesActive => false;
    public override bool AllowMultipleInstances => false;

    private const float LootDistanceDisplay = 140f;
    private const float PickupDistanceDisplay = 150f;
    private const float StoreDistanceDisplay = 150f;
    private const float AirlockApproachDisplay = 140f;
    private const float MaxStuckBeforeSkipSeconds = 12f;
    private const int DesiredSpareOxygenTanks = 1;
    private const int DesiredSpareBatteries = 1;

    private readonly NavigationHelper _nav = new();
    private readonly HashSet<Character> _ignoredTargets = new();
    private readonly HashSet<Item> _lootedItems = new();
    private readonly HashSet<Item> _unreachableGear = new();
    private readonly HashSet<Item> _failedToStoreItems = new();
    private readonly Dictionary<string, List<string>> _storedSummary = new(StringComparer.OrdinalIgnoreCase);

    private BotLootState _state = BotLootState.Scanning;
    private Character? _currentTarget;
    private Item? _currentGearTarget;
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
    private float _stateTimer;
    private float _lootTimer;
    private float _targetElapsedTimer;
    private Vector2 _lastGoalPos;
    private AIObjectiveGoTo? _indoorGoTo;
    private bool _orderDismissed;

    // Populated by Harmony postfix on HumanAIController.OnAttacked
    public Character? RecentAttacker { get; private set; }
    public double RecentAttackTime { get; private set; } = -999;

    private enum GearStep
    {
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
        SpareBatteries,
        SpareOxygen,
        Scooter,
        Suit,
        Done
    }

    public AIObjectiveLootNearbyMonsters(
        Character character,
        AIObjectiveManager objectiveManager,
        float priorityModifier = 1f,
        Identifier option = default)
        : base(character, objectiveManager, priorityModifier, option)
    {
        _lastHealth = character.Health;
        BotStatusTracker.UpdateStatus(character, BotLootState.Scanning, "Scanning for nearby dead monsters...", speak: false);
    }

    public void NotifyAttacked(Character? attacker)
    {
        if (attacker == null || attacker == character || attacker.Removed) return;
        RecentAttacker = attacker;
        RecentAttackTime = Timing.TotalTime;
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

        _stateTimer += deltaTime;
        var mainSub = Submarine.MainSub;
        var equippedSuit = EquipmentHelper.GetEquippedDivingSuit(character);
        bool isOutside = character.CurrentHull == null || (mainSub != null && character.CurrentHull.Submarine != mainSub && !mainSub.GetConnectedSubs().Contains(character.CurrentHull.Submarine));

        // Track breadcrumb trail outside sub for cave backtracking
        _nav.RecordBreadcrumb(character);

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
                BeginRetreat(danger.Reason, danger.IsUrgentAttack);
            }
            else if (danger.InDanger && danger.IsUrgentAttack && _state == BotLootState.Preparing)
            {
                BotStatusTracker.UpdateStatus(character, BotLootState.Retreating, danger.Reason, speak: true, urgent: true);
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
            entry.MonstersRemaining = MonsterLootHelper.FindDeadMonstersInRange(mainSub, ModConfig.Instance.LootRangeMeters, _ignoredTargets, character).Count;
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
            case BotLootState.Completed:
                FinishAndDismiss("Order complete.");
                break;
        }
    }

    private void SetState(BotLootState newState)
    {
        if (_state == newState) return;
        _state = newState;
        _stateTimer = 0f;
        _targetElapsedTimer = 0f;
        ClearSubGoTo();
        _nav.ResetProgressTracking(character.WorldPosition);
    }

    private void ClearSubGoTo()
    {
        _indoorGoTo = null;
    }

    private void BeginRetreat(string reason, bool urgent)
    {
        _retreatReason = reason;
        _returningDueToDanger = true;
        _returningBecauseInventoryFull = false;
        _currentTarget = null;
        SetState(BotLootState.Retreating);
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

        float requiredDepth = EquipmentHelper.GetRequiredDepthForTarget(character, mainSub, ModConfig.Instance.LootRangeMeters);
        var equippedSuit = EquipmentHelper.GetEquippedDivingSuit(character);
        var ownedScooter = EquipmentHelper.GetOwnedScooter(character);

        switch (_gearStep)
        {
            case GearStep.Suit:
            {
                if (EquipmentHelper.IsSuitSuitableForDepth(equippedSuit, requiredDepth, character))
                {
                    _currentGearTarget = null;
                    _gearStep = GearStep.SuitOxygen;
                    return;
                }

                var bestSuit = EquipmentHelper.FindBestDivingSuit(character, mainSub, requiredDepth);
                if (bestSuit == null || _unreachableGear.Contains(bestSuit))
                {
                    BotStatusTracker.UpdateStatus(character, BotLootState.Preparing, "No suitable diving suit found for this depth!", speak: true, urgent: true);
                    FinishAndDismiss("Aborting: cannot find a suitable diving suit for current depth.");
                    return;
                }

                if (bestSuit.ParentInventory?.Owner == character)
                {
                    // Equip suit into OuterClothes
                    bestSuit.ParentInventory.RemoveItem(bestSuit);
                    character.Inventory.TryPutItem(bestSuit, character, new List<InvSlotType> { InvSlotType.OuterClothes }, createNetworkEvent: false);
                    _currentGearTarget = null;
                    _gearStep = GearStep.SuitOxygen;
                    return;
                }

                BotStatusTracker.UpdateStatus(character, BotLootState.Preparing, $"Getting diving suit ({bestSuit.Name}) for {requiredDepth:0}m depth", speak: true);
                if (WalkToItemAndPickup(bestSuit, deltaTime))
                {
                    bestSuit.ParentInventory?.RemoveItem(bestSuit);
                    character.Inventory.TryPutItem(bestSuit, character, new List<InvSlotType> { InvSlotType.OuterClothes }, createNetworkEvent: false);
                    _currentGearTarget = null;
                    _gearStep = GearStep.SuitOxygen;
                }
                break;
            }

            case GearStep.SuitOxygen:
            {
                if (equippedSuit == null)
                {
                    _gearStep = GearStep.Suit;
                    return;
                }

                var suitTank = EquipmentHelper.GetOxygenTankInSuit(equippedSuit);
                if (suitTank != null && suitTank.ConditionPercentage >= 75f)
                {
                    _currentGearTarget = null;
                    _gearStep = GearStep.SpareOxygen;
                    return;
                }

                var exclude = suitTank != null ? new HashSet<Item> { suitTank } : null;
                var bestTank = EquipmentHelper.FindBestOxygenTank(character, minConditionPercent: 75f, exclude)
                               ?? EquipmentHelper.FindBestOxygenTank(character, minConditionPercent: 40f, exclude);

                if (bestTank == null)
                {
                    if (suitTank != null && suitTank.ConditionPercentage >= 35f)
                    {
                        BotStatusTracker.UpdateStatus(character, BotLootState.Preparing, $"Using current oxygen tank ({suitTank.ConditionPercentage:0}%)", speak: false);
                        _gearStep = GearStep.SpareOxygen;
                        return;
                    }
                    FinishAndDismiss("Aborting: cannot find enough oxygen tanks.");
                    return;
                }

                if (bestTank.ParentInventory?.Owner == character)
                {
                    InsertTankIntoSuit(bestTank, equippedSuit);
                    _gearStep = GearStep.SpareOxygen;
                    return;
                }

                BotStatusTracker.UpdateStatus(character, BotLootState.Preparing, $"Getting oxygen tank ({bestTank.ConditionPercentage:0}%)", speak: true);
                if (WalkToItemAndPickup(bestTank, deltaTime))
                {
                    InsertTankIntoSuit(bestTank, equippedSuit);
                    _currentGearTarget = null;
                    _gearStep = GearStep.SpareOxygen;
                }
                break;
            }

            case GearStep.SpareOxygen:
            {
                var spares = EquipmentHelper.GetSpareOxygenTanks(character, equippedSuit);
                if (spares.Count >= DesiredSpareOxygenTanks || !MonsterLootHelper.HasFreeInventorySlot(character))
                {
                    _currentGearTarget = null;
                    _gearStep = GearStep.Scooter;
                    return;
                }

                var exclude = new HashSet<Item>(spares);
                var suitTank = EquipmentHelper.GetOxygenTankInSuit(equippedSuit);
                if (suitTank != null) exclude.Add(suitTank);

                var bestSpare = EquipmentHelper.FindBestOxygenTank(character, minConditionPercent: 70f, exclude)
                                ?? EquipmentHelper.FindBestOxygenTank(character, minConditionPercent: 40f, exclude);
                if (bestSpare == null || _unreachableGear.Contains(bestSpare))
                {
                    if (!_hasSpokenNoSpareO2)
                    {
                        _hasSpokenNoSpareO2 = true;
                        BotStatusTracker.ForceSpeak(character, "No spare oxygen tank found, proceeding carefully.");
                    }
                    _gearStep = GearStep.Scooter;
                    return;
                }

                BotStatusTracker.UpdateStatus(character, BotLootState.Preparing, $"Grabbing spare oxygen tank ({bestSpare.ConditionPercentage:0}%)", speak: false);
                if (WalkToItemAndPickup(bestSpare, deltaTime))
                {
                    bestSpare.ParentInventory?.RemoveItem(bestSpare);
                    character.Inventory.TryPutItem(bestSpare, character, CharacterInventory.AnySlot, createNetworkEvent: false);
                    _currentGearTarget = null;
                    _gearStep = GearStep.Scooter;
                }
                break;
            }

            case GearStep.Scooter:
            {
                if (ownedScooter != null)
                {
                    _currentGearTarget = null;
                    _gearStep = GearStep.ScooterBattery;
                    return;
                }

                var bestScooter = EquipmentHelper.FindBestScooter(character);
                if (bestScooter == null || _unreachableGear.Contains(bestScooter))
                {
                    if (!_hasSpokenNoScooter)
                    {
                        _hasSpokenNoScooter = true;
                        BotStatusTracker.ForceSpeak(character, "No scooter found, swimming instead.");
                    }
                    _gearStep = GearStep.Done;
                    return;
                }

                BotStatusTracker.UpdateStatus(character, BotLootState.Preparing, "Picking up underwater scooter", speak: true);
                if (WalkToItemAndPickup(bestScooter, deltaTime))
                {
                    bestScooter.ParentInventory?.RemoveItem(bestScooter);
                    character.Inventory.TryPutItem(bestScooter, character, CharacterInventory.AnySlot, createNetworkEvent: false);
                    _currentGearTarget = null;
                    _gearStep = GearStep.ScooterBattery;
                }
                break;
            }

            case GearStep.ScooterBattery:
            {
                if (ownedScooter == null)
                {
                    _gearStep = GearStep.Done;
                    return;
                }

                var bat = EquipmentHelper.GetBatteryInItem(ownedScooter);
                if (bat != null && bat.ConditionPercentage >= 60f)
                {
                    _currentGearTarget = null;
                    _gearStep = GearStep.SpareBattery;
                    return;
                }

                var exclude = bat != null ? new HashSet<Item> { bat } : null;
                var bestBat = EquipmentHelper.FindBestBattery(character, minConditionPercent: 60f, exclude)
                              ?? EquipmentHelper.FindBestBattery(character, minConditionPercent: 25f, exclude);
                if (bestBat == null || _unreachableGear.Contains(bestBat))
                {
                    _gearStep = GearStep.SpareBattery;
                    return;
                }

                if (bestBat.ParentInventory?.Owner == character)
                {
                    InsertBatteryIntoScooter(bestBat, ownedScooter);
                    _gearStep = GearStep.SpareBattery;
                    return;
                }

                BotStatusTracker.UpdateStatus(character, BotLootState.Preparing, $"Getting charged battery ({bestBat.ConditionPercentage:0}%) for scooter", speak: true);
                if (WalkToItemAndPickup(bestBat, deltaTime))
                {
                    InsertBatteryIntoScooter(bestBat, ownedScooter);
                    _currentGearTarget = null;
                    _gearStep = GearStep.SpareBattery;
                }
                break;
            }

            case GearStep.SpareBattery:
            {
                if (ownedScooter == null || !MonsterLootHelper.HasFreeInventorySlot(character))
                {
                    _gearStep = GearStep.Done;
                    return;
                }

                var spares = EquipmentHelper.GetSpareBatteries(character, ownedScooter);
                if (spares.Count >= DesiredSpareBatteries)
                {
                    _gearStep = GearStep.Done;
                    return;
                }

                var exclude = new HashSet<Item>(spares);
                var currentBat = EquipmentHelper.GetBatteryInItem(ownedScooter);
                if (currentBat != null) exclude.Add(currentBat);

                var bestSpare = EquipmentHelper.FindBestBattery(character, minConditionPercent: 50f, exclude);
                if (bestSpare == null || _unreachableGear.Contains(bestSpare))
                {
                    if (!_hasSpokenNoSpareBattery)
                    {
                        _hasSpokenNoSpareBattery = true;
                        BotStatusTracker.ForceSpeak(character, "No spare battery found, continuing.");
                    }
                    _gearStep = GearStep.Done;
                    return;
                }

                BotStatusTracker.UpdateStatus(character, BotLootState.Preparing, $"Grabbing spare battery ({bestSpare.ConditionPercentage:0}%)", speak: false);
                if (WalkToItemAndPickup(bestSpare, deltaTime))
                {
                    bestSpare.ParentInventory?.RemoveItem(bestSpare);
                    character.Inventory.TryPutItem(bestSpare, character, CharacterInventory.AnySlot, createNetworkEvent: false);
                    _currentGearTarget = null;
                    _gearStep = GearStep.Done;
                }
                break;
            }

            case GearStep.Done:
                ClearSubGoTo();
                _equipmentReady = true;
                BotStatusTracker.ForceSpeak(character, "Equipment ready. Heading out to loot nearby monsters.");
                SetState(BotLootState.Scanning);
                break;
        }
    }

    private bool WalkToItemAndPickup(Item targetItem, float deltaTime)
    {
        if (_currentGearTarget != targetItem)
        {
            _currentGearTarget = targetItem;
            _targetElapsedTimer = 0f;
            ClearSubGoTo();
        }

        _targetElapsedTimer += deltaTime;
        NavigationHelper.TryOpenNearbyDoors(character);

        float dist = Vector2.Distance(character.WorldPosition, targetItem.WorldPosition);
        if (dist <= PickupDistanceDisplay)
        {
            ClearSubGoTo();
            return true;
        }

        if (_targetElapsedTimer > 25f)
        {
            _unreachableGear.Add(targetItem);
            _currentGearTarget = null;
            ClearSubGoTo();
            return false;
        }

        EnsureIndoorGoTo(targetItem, allowOutside: false);
        _indoorGoTo?.ForceAct(deltaTime);
        return false;
    }

    private void InsertTankIntoSuit(Item newTank, Item suit)
    {
        if (suit.OwnInventory == null) return;
        var oldTank = EquipmentHelper.GetOxygenTankInSuit(suit);
        if (oldTank != null)
        {
            suit.OwnInventory.RemoveItem(oldTank);
            character.Inventory.TryPutItem(oldTank, character, CharacterInventory.AnySlot, createNetworkEvent: false);
        }
        newTank.ParentInventory?.RemoveItem(newTank);
        if (!suit.OwnInventory.TryPutItem(newTank, character, createNetworkEvent: false))
        {
            character.Inventory.TryPutItem(newTank, character, CharacterInventory.AnySlot, createNetworkEvent: false);
        }
    }

    private void InsertBatteryIntoScooter(Item newBattery, Item scooter)
    {
        if (scooter.OwnInventory == null) return;
        var oldBat = EquipmentHelper.GetBatteryInItem(scooter);
        if (oldBat != null)
        {
            scooter.OwnInventory.RemoveItem(oldBat);
            character.Inventory.TryPutItem(oldBat, character, CharacterInventory.AnySlot, createNetworkEvent: false);
        }
        newBattery.ParentInventory?.RemoveItem(newBattery);
        if (!scooter.OwnInventory.TryPutItem(newBattery, character, createNetworkEvent: false))
        {
            character.Inventory.TryPutItem(newBattery, character, CharacterInventory.AnySlot, createNetworkEvent: false);
        }
    }

    private void EnsureIndoorGoTo(ISpatialEntity target, bool allowOutside)
    {
        if (_indoorGoTo == null || _indoorGoTo.Target != target || _indoorGoTo.Abandon)
        {
            // Keep as a standalone helper (do not call AddSubObjective) so our Act() runs every tick
            // for continuous danger/oxygen/door monitoring and live status updates.
            _indoorGoTo = new AIObjectiveGoTo(target, character, objectiveManager, getDivingGearIfNeeded: false)
            {
                AllowGoingOutside = allowOutside,
                UsePathingOutside = allowOutside,
                CloseEnough = 90f,
                SpeakIfFails = false
            };
        }
    }

    // ------------------------------------------------------------------
    // 2. SCANNING FOR MONSTERS
    // ------------------------------------------------------------------
    private void UpdateScanning(Submarine? mainSub)
    {
        var range = ModConfig.Instance.LootRangeMeters;
        var candidates = MonsterLootHelper.FindDeadMonstersInRange(mainSub, range, _ignoredTargets, character);
        var entry = BotStatusTracker.GetOrCreate(character);
        entry.MonstersRemaining = candidates.Count;

        if (candidates.Count == 0)
        {
            // If we never equipped gear or looted anything yet, finish immediately without touching equipment!
            if (!_equipmentReady && !_hasEquippedGear && _lootedItems.Count == 0)
            {
                FinishAndDismiss($"No dead monsters with loot found within {range:0}m.");
                return;
            }

            if (character.CurrentHull != null && (mainSub == null || character.CurrentHull.Submarine == mainSub))
            {
                SetState(BotLootState.Storing);
                _storeStep = StoreStep.Loot;
                BotStatusTracker.UpdateStatus(character, BotLootState.Storing, "All monsters in range looted. Storing gear and loot.", speak: true);
            }
            else
            {
                _returningBecauseInventoryFull = false;
                SetState(BotLootState.Returning);
                BotStatusTracker.UpdateStatus(character, BotLootState.Returning, "All monsters in range looted! Returning to sub.", speak: true);
            }
            return;
        }

        // Check if inventory has room
        if (!MonsterLootHelper.HasFreeInventorySlot(character))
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
            _gearStep = GearStep.Suit;
            SetState(BotLootState.Preparing);
            BotStatusTracker.UpdateStatus(
                character,
                BotLootState.Preparing,
                $"Found {candidates.Count} dead monster(s) to loot. Preparing equipment.",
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
        _nav.ResetProgressTracking(character.WorldPosition);

        float distMeters = MonsterLootHelper.DisplayToMeters(Vector2.Distance(character.WorldPosition, nearest.WorldPosition));
        string name = MonsterLootHelper.GetMonsterDisplayName(nearest);
        SetState(BotLootState.MovingToTarget);
        BotStatusTracker.UpdateStatus(character, BotLootState.MovingToTarget, $"Heading to loot {name} ({distMeters:0}m)", speak: true, targetName: name, distanceMeters: distMeters);
    }

    // ------------------------------------------------------------------
    // 3. MOVING TO TARGET (SUB + AIRLOCKS + CAVES + SCOOTER)
    // ------------------------------------------------------------------
    private void UpdateMovingToTarget(float deltaTime, Submarine? mainSub)
    {
        if (_currentTarget == null || _currentTarget.Removed || !MonsterLootHelper.IsLootableMonster(_currentTarget, character))
        {
            _currentTarget = null;
            SetState(BotLootState.Scanning);
            return;
        }

        _targetElapsedTimer += deltaTime;
        float distDisplay = Vector2.Distance(character.WorldPosition, _currentTarget.WorldPosition);
        float distMeters = MonsterLootHelper.DisplayToMeters(distDisplay);
        string targetName = MonsterLootHelper.GetMonsterDisplayName(_currentTarget);

        bool targetInsideSub = _currentTarget.CurrentHull != null && mainSub != null &&
                               (_currentTarget.CurrentHull.Submarine == mainSub || mainSub.GetConnectedSubs().Contains(_currentTarget.CurrentHull.Submarine));
        bool botInsideSub = character.CurrentHull != null && mainSub != null &&
                            (character.CurrentHull.Submarine == mainSub || mainSub.GetConnectedSubs().Contains(character.CurrentHull.Submarine));

        if (distDisplay <= LootDistanceDisplay)
        {
            ClearSubGoTo();
            _lootTimer = 0f;
            SetState(BotLootState.Looting);
            BotStatusTracker.UpdateStatus(character, BotLootState.Looting, $"Looting {targetName}...", speak: true, targetName: targetName, distanceMeters: 0f);
            return;
        }

        // Skip target if stuck too long or taking unreasonably long
        if (_nav.TotalStuckSeconds > MaxStuckBeforeSkipSeconds || _targetElapsedTimer > 90f)
        {
            _ignoredTargets.Add(_currentTarget);
            BotStatusTracker.ForceSpeak(character, $"Cannot reach {targetName}, skipping to next monster.");
            _currentTarget = null;
            SetState(BotLootState.Scanning);
            return;
        }

        bool inCave = NavigationHelper.IsInsideCave(character.WorldPosition) || NavigationHelper.IsInsideCave(_currentTarget.WorldPosition);
        string moveMsg = (botInsideSub && !targetInsideSub)
            ? $"Exiting sub via airlock to loot {targetName} ({distMeters:0}m)"
            : inCave
                ? $"Navigating cave to loot {targetName} ({distMeters:0}m)"
                : $"Swimming to loot {targetName} ({distMeters:0}m)";

        BotStatusTracker.UpdateStatus(character, BotLootState.MovingToTarget, moveMsg, speak: false, targetName: targetName, distanceMeters: distMeters);

        var scooter = EquipmentHelper.GetOwnedScooter(character);
        NavigationHelper.TryOpenNearbyDoors(character);

        // Case A: Both inside sub -> use Barotrauma's built-in interior pathfinder
        if (botInsideSub && targetInsideSub)
        {
            EquipmentHelper.UnequipScooter(character, scooter);
            EnsureIndoorGoTo(_currentTarget, allowOutside: false);
            _indoorGoTo?.ForceAct(deltaTime);
            return;
        }

        // Case B: Bot inside sub, target outside -> guide through closest airlock door!
        if (botInsideSub && !targetInsideSub)
        {
            EquipmentHelper.UnequipScooter(character, scooter);
            var airlock = NavigationHelper.FindBestAirlockDoor(character, mainSub);
            if (airlock?.Item != null)
            {
                EnsureIndoorGoTo(airlock.Item, allowOutside: true);
                _indoorGoTo?.ForceAct(deltaTime);

                if (Vector2.Distance(character.WorldPosition, airlock.Item.WorldPosition) < AirlockApproachDisplay)
                {
                    airlock.TrySetState(open: true, isNetworkMessage: false, sendNetworkMessage: false);
                    _nav.UpdateOutsideSteering(character, SteeringManager, _currentTarget.WorldPosition, deltaTime, scooter, allowScooter: true);
                }
            }
            else
            {
                EnsureIndoorGoTo(_currentTarget, allowOutside: true);
                _indoorGoTo?.ForceAct(deltaTime);
            }
            return;
        }

        // Case C: Bot outside sub, navigating to outside target (including caves!)
        ClearSubGoTo();
        _nav.UpdateOutsideSteering(character, SteeringManager, _currentTarget.WorldPosition, deltaTime, scooter, allowScooter: true);
        _lastGoalPos = _currentTarget.WorldPosition;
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

        string name = MonsterLootHelper.GetMonsterDisplayName(_currentTarget);
        var items = MonsterLootHelper.GetLootableItems(_currentTarget, character);
        int taken = 0;

        foreach (var item in items)
        {
            if (!MonsterLootHelper.HasFreeInventorySlot(character))
            {
                BotStatusTracker.ForceSpeak(character, $"Inventory full while looting {name}! Returning to sub to drop off.");
                _returningBecauseInventoryFull = true;
                SetState(BotLootState.Returning);
                return;
            }

            item.ParentInventory?.RemoveItem(item);
            if (character.Inventory.TryPutItem(item, character, CharacterInventory.AnySlot, createNetworkEvent: false))
            {
                _lootedItems.Add(item);
                taken++;
                BotStatusTracker.GetOrCreate(character).ItemsLooted++;
            }
        }

        if (MonsterLootHelper.GetLootableItems(_currentTarget, character).Count == 0)
        {
            _currentTarget.MarkedAsLooted ??= new HashSet<Identifier>();
            _currentTarget.MarkedAsLooted.Add(Plugin.OrderIdentifier);
            BotStatusTracker.GetOrCreate(character).MonstersLooted++;
        }

        BotStatusTracker.ForceSpeak(character, taken > 0
            ? $"Looted {taken} item(s) from {name}."
            : $"Finished checking {name}.");

        _currentTarget = null;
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
        bool insideSub = character.CurrentHull != null &&
                         (character.CurrentHull.Submarine == mainSub || mainSub.GetConnectedSubs().Contains(character.CurrentHull.Submarine));

        if (insideSub)
        {
            ClearSubGoTo();
            _nav.ClearBreadcrumbs();
            var scooter = EquipmentHelper.GetOwnedScooter(character);
            EquipmentHelper.UnequipScooter(character, scooter);

            // Check if returning because of full inventory with safe conditions
            if (_returningBecauseInventoryFull && !isRetreat)
            {
                SetState(BotLootState.Storing);
                _storeStep = StoreStep.Loot;
                BotStatusTracker.UpdateStatus(character, BotLootState.Storing, "Back inside sub. Dropping off loot before continuing.", speak: true);
            }
            else
            {
                SetState(BotLootState.Storing);
                _storeStep = StoreStep.Loot;
                BotStatusTracker.UpdateStatus(
                    character,
                    BotLootState.Storing,
                    isRetreat ? $"Back safely inside sub ({_retreatReason}). Storing items." : "Back inside sub. Storing equipment and loot.",
                    speak: true);
            }
            return;
        }

        NavigationHelper.TryOpenNearbyDoors(character);
        var airlock = NavigationHelper.FindBestAirlockDoor(character, mainSub);
        Vector2 subTargetWorld = airlock?.Item?.WorldPosition ?? mainSub.WorldPosition;
        float distMeters = MonsterLootHelper.DisplayToMeters(Vector2.Distance(character.WorldPosition, subTargetWorld));

        string msg = isRetreat
            ? $"{_retreatReason} ({distMeters:0}m to sub)"
            : $"Returning to sub via airlock ({distMeters:0}m)";
        BotStatusTracker.UpdateStatus(character, state, msg, speak: false, distanceMeters: distMeters);

        // First backtrack out of caves via breadcrumbs!
        Vector2 navTarget = subTargetWorld;
        if (distMeters > 8f && _nav.TryGetNextRetreatBreadcrumb(character, out var crumb))
        {
            navTarget = crumb;
        }

        var ownedScooter = EquipmentHelper.GetOwnedScooter(character);
        _nav.UpdateOutsideSteering(character, SteeringManager, navTarget, deltaTime, ownedScooter, allowScooter: true);

        // Once close to the airlock, open it and push cleanly inside
        if (airlock != null && Vector2.Distance(character.WorldPosition, airlock.Item.WorldPosition) < AirlockApproachDisplay * 1.4f)
        {
            airlock.TrySetState(open: true, isNetworkMessage: false, sendNetworkMessage: false);
            var subHullCenter = airlock.Item.CurrentHull?.WorldPosition ?? mainSub.WorldPosition;
            _nav.UpdateOutsideSteering(character, SteeringManager, subHullCenter, deltaTime, ownedScooter, allowScooter: false);
        }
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
                _lootedItems.RemoveWhere(i => i == null || i.Removed || i.ParentInventory?.Owner != character);
                var nextLoot = _lootedItems.FirstOrDefault();
                if (nextLoot == null)
                {
                    if (_returningBecauseInventoryFull && !_returningDueToDanger)
                    {
                        _returningBecauseInventoryFull = false;
                        ClearSubGoTo();
                        BotStatusTracker.ForceSpeak(character, "Loot stored! Heading back out for remaining monsters.");
                        SetState(BotLootState.Preparing);
                        _gearStep = GearStep.SuitOxygen;
                        return;
                    }
                    _storeStep = StoreStep.SpareBatteries;
                    ClearActiveStoreTarget();
                    return;
                }

                var targetContainer = StorageHelper.FindLootContainer(character, nextLoot, mainSub);
                if (targetContainer == null)
                {
                    _lootedItems.Remove(nextLoot);
                    RecordStored("Loot (no free container)", nextLoot.Name);
                    return;
                }

                if (WalkAndStore(nextLoot, targetContainer, "loot", deltaTime))
                {
                    _lootedItems.Remove(nextLoot);
                }
                break;
            }

            case StoreStep.SpareBatteries:
            {
                var spares = EquipmentHelper.GetSpareBatteries(character, scooter)
                    .Where(i => !_failedToStoreItems.Contains(i))
                    .ToList();
                var nextBat = spares.FirstOrDefault();
                if (nextBat == null)
                {
                    _storeStep = StoreStep.SpareOxygen;
                    ClearActiveStoreTarget();
                    return;
                }

                var targetContainer = StorageHelper.FindBatteryContainer(character, nextBat, mainSub);
                if (targetContainer == null)
                {
                    _failedToStoreItems.Add(nextBat);
                    _storeStep = StoreStep.SpareOxygen;
                    ClearActiveStoreTarget();
                    return;
                }

                WalkAndStore(nextBat, targetContainer, "spare battery", deltaTime);
                break;
            }

            case StoreStep.SpareOxygen:
            {
                var spares = EquipmentHelper.GetSpareOxygenTanks(character, equippedSuit)
                    .Where(i => !_failedToStoreItems.Contains(i))
                    .ToList();
                var nextTank = spares.FirstOrDefault();
                if (nextTank == null)
                {
                    _storeStep = StoreStep.Scooter;
                    ClearActiveStoreTarget();
                    return;
                }

                var targetContainer = StorageHelper.FindOxygenTankContainer(character, nextTank, mainSub);
                if (targetContainer == null)
                {
                    _failedToStoreItems.Add(nextTank);
                    _storeStep = StoreStep.Scooter;
                    ClearActiveStoreTarget();
                    return;
                }

                WalkAndStore(nextTank, targetContainer, "spare oxygen tank", deltaTime);
                break;
            }

            case StoreStep.Scooter:
            {
                if (scooter == null || _failedToStoreItems.Contains(scooter))
                {
                    _storeStep = StoreStep.Suit;
                    ClearActiveStoreTarget();
                    return;
                }

                EquipmentHelper.UnequipScooter(character, scooter);
                var targetContainer = StorageHelper.FindScooterContainer(character, scooter, mainSub);
                if (targetContainer == null)
                {
                    _failedToStoreItems.Add(scooter);
                    _storeStep = StoreStep.Suit;
                    ClearActiveStoreTarget();
                    return;
                }

                WalkAndStore(scooter, targetContainer, "scooter", deltaTime);
                break;
            }

            case StoreStep.Suit:
            {
                if (equippedSuit == null || _failedToStoreItems.Contains(equippedSuit))
                {
                    _storeStep = StoreStep.Done;
                    ClearActiveStoreTarget();
                    return;
                }

                // Keep suit on if the sub is flooded / unsafe / low oxygen!
                if (!StorageHelper.IsSafeToRemoveSuit(character))
                {
                    BotStatusTracker.ForceSpeak(character, "Keeping diving suit on because the hull is unsafe.");
                    _storeStep = StoreStep.Done;
                    return;
                }

                var locker = StorageHelper.FindDivingSuitLocker(character, equippedSuit, mainSub);
                if (locker == null)
                {
                    BotStatusTracker.ForceSpeak(character, "No free diving suit locker found, keeping suit equipped.");
                    _storeStep = StoreStep.Done;
                    return;
                }

                WalkAndStore(equippedSuit, locker, "diving suit", deltaTime);
                break;
            }

            case StoreStep.Done:
            {
                var summaryParts = _storedSummary.Select(kv =>
                {
                    var items = string.Join(", ", kv.Value.Distinct());
                    return $"{items} in {kv.Key}";
                }).ToList();

                var lootedCount = BotStatusTracker.GetOrCreate(character).MonstersLooted;
                string prefix = _returningDueToDanger
                    ? $"Retreated safely ({_retreatReason})."
                    : $"Done! Looted {lootedCount} monster(s).";

                string finalMsg = summaryParts.Count > 0
                    ? $"{prefix} Stored: {string.Join("; ", summaryParts)}."
                    : $"{prefix} Nothing needed storing.";

                FinishAndDismiss(finalMsg);
                break;
            }
        }
    }

    private void ClearActiveStoreTarget()
    {
        _itemToStore = null;
        _containerToStoreIn = null;
        ClearSubGoTo();
    }

    private bool WalkAndStore(Item item, ItemContainer container, string label, float deltaTime)
    {
        if (_itemToStore != item || _containerToStoreIn != container)
        {
            _itemToStore = item;
            _containerToStoreIn = container;
            _targetElapsedTimer = 0f;
            ClearSubGoTo();
        }

        _targetElapsedTimer += deltaTime;
        NavigationHelper.TryOpenNearbyDoors(character);

        var loc = StorageHelper.GetStorageLocation(container);
        float dist = Vector2.Distance(character.WorldPosition, container.Item.WorldPosition);
        BotStatusTracker.UpdateStatus(character, BotLootState.Storing, $"Storing {item.Name} in {loc.Format()}", speak: false);

        if (dist <= StoreDistanceDisplay || _targetElapsedTimer > 20f)
        {
            bool ok = StorageHelper.TryTransferItemToContainer(character, item, container);
            if (ok)
            {
                RecordStored(loc.Format(), item.Name);
            }
            else
            {
                _failedToStoreItems.Add(item);
            }
            ClearActiveStoreTarget();
            return true;
        }

        EnsureIndoorGoTo(container.Item, allowOutside: false);
        _indoorGoTo?.ForceAct(deltaTime);
        return false;
    }

    private void RecordStored(string location, string itemName)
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
        ClearSubGoTo();

        BotStatusTracker.UpdateStatus(character, BotLootState.Completed, message, speak: true, urgent: true);

        if (!_orderDismissed)
        {
            _orderDismissed = true;
            try
            {
                var currentOrder = character.CurrentOrders.FirstOrDefault(o => o.Identifier == Plugin.OrderIdentifier);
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
        _completed = false;
        _orderDismissed = false;
        _state = BotLootState.Scanning;
        _equipmentReady = false;
        _hasEquippedGear = false;
        _gearStep = GearStep.Suit;
        _storeStep = StoreStep.Loot;
        _currentTarget = null;
        _currentGearTarget = null;
        _returningBecauseInventoryFull = false;
        _returningDueToDanger = false;
        _retreatReason = "";
        _nav.ClearBreadcrumbs();
        _ignoredTargets.Clear();
        _unreachableGear.Clear();
        _failedToStoreItems.Clear();
        _storedSummary.Clear();
        ClearSubGoTo();
    }
}
