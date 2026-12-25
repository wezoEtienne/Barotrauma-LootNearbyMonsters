namespace LootNearbyMonsters;

public enum AirlockPosition
{
    /// <summary>In front of the first door, or still in its doorway</summary>
    Approaching,
    /// <summary>Between the doors, clear of the first one</summary>
    Inside,
    /// <summary>Through the second door</summary>
    Past
}

/// <summary>
/// Decides which door of an airlock the bot has to leave alone, so that it never holds both open.
/// </summary>
public static class AirlockRules
{
    /// <returns>For each door, whether the bot must not open it now. Doors that are already open are never blocked.</returns>
    public static (bool First, bool Second) GetBlockedDoors(AirlockPosition position, bool firstOpen, bool secondOpen)
    {
        // Behind the bot, the first door has served its purpose: opening it again would only undo the interlock.
        bool blockFirst = position != AirlockPosition.Approaching;
        // Don't reach for the second door before having passed the first one.
        bool blockSecond = position == AirlockPosition.Approaching;
        return (blockFirst && !firstOpen, blockSecond && !secondOpen);
    }
}
