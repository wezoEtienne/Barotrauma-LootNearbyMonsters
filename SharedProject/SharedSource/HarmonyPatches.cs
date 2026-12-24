using Barotrauma;
using HarmonyLib;

namespace LootNearbyMonsters;

[HarmonyPatch]
public static class HarmonyPatches
{
    [HarmonyPatch(typeof(AIObjectiveManager), nameof(AIObjectiveManager.CreateObjective))]
    [HarmonyPrefix]
    public static bool CreateObjectivePrefix(
        AIObjectiveManager __instance,
        Order order,
        float priorityModifier,
        bool isSubObjective,
        ref AIObjective? __result)
    {
        if (order == null || order.Identifier != Plugin.OrderIdentifier)
        {
            return true; // Run vanilla
        }

        // Locate the character owning this AIObjectiveManager
        var character = __instance.HumanAIController?.Character;
        if (character == null || character.Removed)
        {
            return true;
        }

        __result = new AIObjectiveLootNearbyMonsters(character, __instance, priorityModifier, order.Option);
        return false; // Skip vanilla
    }

    [HarmonyPatch(typeof(HumanAIController), nameof(HumanAIController.OnAttacked))]
    [HarmonyPostfix]
    public static void OnAttackedPostfix(HumanAIController __instance, Character attacker, AttackResult attackResult)
    {
        if (__instance?.ObjectiveManager == null || attacker == null) return;

        foreach (var obj in __instance.ObjectiveManager.Objectives)
        {
            if (obj is AIObjectiveLootNearbyMonsters lootObj)
            {
                lootObj.NotifyAttacked(attacker);
            }
        }
    }
}
