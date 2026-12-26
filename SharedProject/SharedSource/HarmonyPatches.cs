using Barotrauma;
using HarmonyLib;

namespace LootNearbyMonsters;

[HarmonyPatch]
public static class HarmonyPatches
{
    [HarmonyPatch(typeof(AIObjectiveFindSafety), "GetPriority")]
    [HarmonyPostfix]
    public static void FindSafetyGetPriorityPostfix(AIObjectiveFindSafety __instance, ref float __result)
    {
        if (__result <= 0f || __result >= AIObjectiveManager.EmergencyObjectivePriority) return;

        var character = __instance.character;
        var mainSub = Submarine.MainSub;
        if (character.Removed || character.IsLowInOxygen || !character.IsProtectedFromPressure || mainSub == null ||
            MonsterLootHelper.IsInsideFriendlySub(character, mainSub))
        {
            return;
        }

        var lootObjective = __instance.objectiveManager.CurrentOrder as AIObjectiveLootNearbyMonsters;
        if (lootObjective?.CanContinueOutside == true)
        {
            __result = 0f;
        }
    }

    [HarmonyPatch(typeof(HumanAIController), nameof(HumanAIController.OnAttacked))]
    [HarmonyPostfix]
    public static void OnAttackedPostfix(HumanAIController __instance, Character attacker, AttackResult attackResult)
    {
        // Attacks by crewmates also end up here: only a hostile, damaging hit should send the bot home.
        if (__instance?.ObjectiveManager == null || attacker == null || attackResult.Damage <= 0f) return;
        if (HumanAIController.IsFriendly(__instance.Character, attacker)) return;

        // Orders are kept in CurrentOrders, not in ObjectiveManager.Objectives.
        var lootObjective = __instance.ObjectiveManager.CurrentOrder as AIObjectiveLootNearbyMonsters ??
                            __instance.ObjectiveManager.GetOrder<AIObjectiveLootNearbyMonsters>();
        lootObjective?.NotifyAttacked(attacker);
    }
}
