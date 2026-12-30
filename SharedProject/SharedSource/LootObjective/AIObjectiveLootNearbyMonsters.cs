using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;

namespace LootNearbyMonsters;

/// <summary>
/// The objective behind both orders, "loot nearby monsters" and "loot wrecks". It's a state machine, see <see cref="BotLootState"/>:
/// scan for loot, prepare the gear, move to a target, loot it, and go on until there is nothing left or the inventory is full.
/// Then return to the sub (or retreat to it when in danger), and store everything.
///
/// This file has the shared state and the main loop. Each phase has a file of its own:
/// Scanning, Preparing, Moving, Looting, Returning and Storing. Travel has the movement they share.
/// </summary>
public sealed partial class AIObjectiveLootNearbyMonsters : AIObjective
{
    // ------------------------------------------------------------------
    // SETTINGS OF THE GAME'S OBJECTIVE SYSTEM
    // ------------------------------------------------------------------
    public override Identifier Identifier { get; set; } = Plugin.OrderIdentifier;
    public override string DebugTag => "lootnearbymonsters";
    public override bool ForceRun => _state == BotLootState.Retreating;
    public override bool IgnoreUnsafeHulls => IsOnTrip;
    // Also while storing, or the game would drop the suit on the floor between two trips.
    // Once the order is over, the game takes the suit off by itself.
    public override bool KeepDivingGearOn => true;
    public override bool KeepDivingGearOnAlsoWhenInactive => _returningBecauseInventoryFull || IsOnTrip;
    public override bool AllowAutomaticItemUnequipping => false;
    protected override bool AllowOutsideSubmarine => true;
    protected override bool AllowInFriendlySubs => true;
    protected override bool AllowInAnySub => true;
    public override bool PrioritizeIfSubObjectivesActive => false;
    public override bool AllowMultipleInstances => false;
    // Run Act() every tick alongside the go-to subobjective, so that danger monitoring never pauses while travelling.
    protected override bool ConcurrentObjectives => true;

    // ------------------------------------------------------------------
    // STATE
    // ------------------------------------------------------------------
    private const float TargetCountRefreshSeconds = 1f;

    // Belongings put away to make room. Kept per character rather than per order, so that if an order
    // is cancelled the next one still gives them back.
    private static readonly ConditionalWeakTable<Character, List<Item>> StowedBelongings = new();
    private List<Item> Stowed => StowedBelongings.GetOrCreateValue(character);

    // Order
    private BotLootState _state = BotLootState.Scanning;
    private bool _completed;
    private bool _orderDismissed;
    private bool _preserveStateOnReset;
    private float _targetCountTimer;
    private readonly HashSet<string> _remarksMade = new();

    // Danger
    private float _lastHealth;
    private bool _returningDueToDanger;
    private string _retreatReason = "";
    private Character? _retreatThreat;

    // Gear
    private GearStep _gearStep = GearStep.Suit;
    private Item? _currentGearTarget;
    private bool _equipmentReady;
    private bool _hasEquippedGear;
    private int _failedSuits;
    private float _requiredDepth;
    private double _requiredDepthTime = double.MinValue;
    private readonly HashSet<Item> _unreachableGear = new();

    // Loot
    private Entity? _currentTarget;
    private float _lootTimer;
    private bool _returningBecauseInventoryFull;
    private readonly HashSet<Entity> _ignoredTargets = new();
    private readonly HashSet<Item> _lootedItems = new();
    private readonly HashSet<Submarine> _ignoredWrecks = new();
    private int _wreckFailures;
    private AITarget? _wreckAiTarget;

    // Storage
    private StoreStep _storeStep = StoreStep.Loot;
    private Item? _itemToStore;
    private ItemContainer? _containerToStoreIn;
    private readonly HashSet<Item> _failedToStoreItems = new();
    private readonly Dictionary<string, List<string>> _storedSummary = new(StringComparer.OrdinalIgnoreCase);
    private int _lootStoredThisTrip;
    private int _tripsWithoutLoot;
    private string _abortReason = "";

    // Travel
    private AIObjectiveGoTo? _goTo;
    private float _targetElapsedTimer;
    private bool _targetOutsideTravelStarted;
    private int _travelFailures;
    private Hull? _lastSubHull;
    private Hull? _returnHull;
    private readonly HashSet<Hull> _failedReturnHulls = new();
    private WayPoint? _outboundWaypoint;
    private readonly HashSet<WayPoint> _failedOutboundWaypoints = new();

    // Getting stuck
    private Vector2 _lastProgressPos;
    private float _noProgressTimer;
    // The places the bot has been to on the way to the current target, to notice when it moves around without getting anywhere
    private readonly HashSet<Point> _visitedCells = new();
    private float _noNewGroundTimer;

    // Populated by Harmony postfix on HumanAIController.OnAttacked
    private Character? _recentAttacker;
    private double _recentAttackTime = -999;

    public bool CanContinueOutside => _equipmentReady && character.IsProtectedFromPressure && !character.IsLowInOxygen;

    private bool IsOnTrip =>
        _state is BotLootState.MovingToTarget or BotLootState.Looting or BotLootState.Returning or BotLootState.Retreating;

    private bool LootsWrecks => Identifier == Plugin.WreckOrderIdentifier;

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
        ReportStatus("Scanning for loot...", speak: true);
    }

    // ------------------------------------------------------------------
    // MAIN LOOP
    // ------------------------------------------------------------------
    protected override float GetPriority()
    {
        if (_completed) return 0f;
        Priority = AIObjectiveManager.HighestOrderPriority * PriorityModifier;
        return Priority;
    }

    protected override bool CheckObjectiveState() => _completed;

    protected override void Act(float deltaTime)
    {
        if (_completed || character.Removed || character.IsDead || character.IsIncapacitated) return;

        var mainSub = Submarine.MainSub;
        if (SubmarineHelper.IsInsideFriendlySub(character, mainSub))
        {
            _lastSubHull = character.CurrentHull;
        }

        ReactToDanger(mainSub);
        if (_completed) return;

        _lastHealth = character.Health;
        RefreshTargetCount(deltaTime, mainSub);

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
                UpdateLooting(deltaTime, mainSub);
                break;
            case BotLootState.Returning:
            case BotLootState.Retreating:
                UpdateReturning(deltaTime, mainSub);
                break;
            case BotLootState.Storing:
                UpdateStoring(deltaTime, mainSub);
                break;
        }
    }

    /// <summary>
    /// Until the bot is on its way home: retreat when in danger outside, or don't even leave when attacked inside.
    /// </summary>
    private void ReactToDanger(Submarine? mainSub)
    {
        if (_state is BotLootState.Returning or BotLootState.Retreating or BotLootState.Storing) return;

        bool isOutside = character.CurrentHull == null ||
                         (mainSub != null && !SubmarineHelper.IsInsideFriendlySub(character, mainSub));
        var danger = SafetyMonitor.CheckForDanger(
            character,
            EquipmentHelper.GetEquippedDivingSuit(character),
            _lastHealth,
            _recentAttacker,
            _recentAttackTime,
            isOutside);
        if (danger == null) return;

        if (isOutside)
        {
            BeginRetreat(danger);
        }
        else if (danger.IsUrgentAttack && _state == BotLootState.Preparing)
        {
            FinishAndDismiss(danger.Reason);
        }
    }

    /// <summary>
    /// Keeps the number of remaining targets in the status overlay up to date.
    /// </summary>
    private void RefreshTargetCount(float deltaTime, Submarine? mainSub)
    {
        _targetCountTimer -= deltaTime;
        if (_targetCountTimer > 0f) return;

        _targetCountTimer = TargetCountRefreshSeconds;
        BotStatusTracker.GetOrCreate(character).MonstersRemaining = FindTargets(mainSub).Count;
    }

    private void SetState(BotLootState newState)
    {
        if (_state == newState) return;
        _state = newState;
        _currentGearTarget = null;
        _targetElapsedTimer = 0f;
        _targetOutsideTravelStarted = false;
        if (newState != BotLootState.Retreating) _retreatThreat = null;
        ClearTravel();
        _visitedCells.Clear();
        ResetProgressTracking();
    }

    public void NotifyAttacked(Character? attacker)
    {
        if (attacker == null || attacker == character || attacker.Removed) return;
        _recentAttacker = attacker;
        _recentAttackTime = Timing.TotalTime;
    }

    // ------------------------------------------------------------------
    // MESSAGES
    // ------------------------------------------------------------------

    /// <summary>
    /// Shows what the bot is doing in the overlay, and optionally says it too.
    /// </summary>
    private void ReportStatus(string text, bool speak = false, bool urgent = false) =>
        BotStatusTracker.UpdateStatus(character, _state, text, speak, urgent);

    /// <summary>
    /// For remarks that aren't worth repeating on every trip.
    /// </summary>
    private void SpeakOnce(string text)
    {
        if (_remarksMade.Add(text)) BotStatusTracker.Speak(character, text);
    }

    // ------------------------------------------------------------------
    // END OF THE ORDER
    // ------------------------------------------------------------------
    private void FinishAndDismiss(string message)
    {
        _completed = true;
        IsCompleted = true;
        ClearGoTo();
        ForgetOutboundWaypoints();

        BotStatusTracker.UpdateStatus(character, BotLootState.Completed, message, speak: true, urgent: true);

        if (_orderDismissed) return;
        _orderDismissed = true;
        DismissOrder();
    }

    private void DismissOrder()
    {
        try
        {
            var dismissal = character.CurrentOrders.FirstOrDefault(o => o.Identifier == Identifier)?.GetDismissal();
            if (dismissal != null)
            {
                character.SetOrder(dismissal, isNewOrder: true, speak: false, force: true);
            }
        }
        catch (Exception ex)
        {
            Plugin.Log($"Failed to dismiss order: {ex.Message}", Color.Orange);
        }
    }

    public override void OnSelected()
    {
        // The base method calls Reset(), but the bot has to carry on where it was interrupted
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
        ForgetOutboundWaypoints();
        ResetProgressTracking();
    }

    public override void Reset()
    {
        base.Reset();
        if (_preserveStateOnReset) return;

        // Order
        _state = BotLootState.Scanning;
        _completed = false;
        _orderDismissed = false;

        // Danger
        _returningDueToDanger = false;
        _retreatReason = "";
        _retreatThreat = null;

        // Gear
        SetGearStep(GearStep.Suit);
        _equipmentReady = false;
        _hasEquippedGear = false;
        _failedSuits = 0;
        _requiredDepthTime = double.MinValue;
        _unreachableGear.Clear();

        // Loot
        _currentTarget = null;
        _returningBecauseInventoryFull = false;
        _ignoredTargets.Clear();
        _ignoredWrecks.Clear();
        _wreckFailures = 0;

        // Storage
        _storeStep = StoreStep.Loot;
        _failedToStoreItems.Clear();
        _storedSummary.Clear();
        _lootStoredThisTrip = 0;
        _tripsWithoutLoot = 0;
        _abortReason = "";

        // Travel
        ClearTravel();
        _targetOutsideTravelStarted = false;
        _lastSubHull = null;
    }
}
