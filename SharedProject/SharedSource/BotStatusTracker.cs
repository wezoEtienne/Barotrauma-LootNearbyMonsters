using System;
using System.Collections.Generic;
using System.Linq;
using Barotrauma;
using Barotrauma.Networking;

namespace LootNearbyMonsters;

public enum BotLootState
{
    Preparing,
    Scanning,
    MovingToTarget,
    Looting,
    Returning,
    Retreating,
    Storing,
    Completed
}

public sealed class BotStatusEntry
{
    public required Character Bot { get; init; }
    public BotLootState State { get; set; } = BotLootState.Preparing;
    public string StatusText { get; set; } = "Starting...";
    public string CurrentTargetName { get; set; } = "";
    public float TargetDistanceMeters { get; set; } = -1f;
    public int MonstersLooted { get; set; }
    public int MonstersRemaining { get; set; }
    public int ItemsLooted { get; set; }
    public string LastSpokenText { get; set; } = "";
    public double LastSpeakTime { get; set; } = -999;
    public double LastUpdatedTime { get; set; }
    public double CompletedAtTime { get; set; } = -1;
}

public static class BotStatusTracker
{
    private const double MinNormalSpeakInterval = 3.0;
    private const double MinUrgentSpeakInterval = 1.5;
    private const double CompletedDisplaySeconds = 20.0;

    private static readonly Dictionary<Character, BotStatusEntry> Entries = new();

    public static BotStatusEntry GetOrCreate(Character bot)
    {
        if (!Entries.TryGetValue(bot, out var entry))
        {
            entry = new BotStatusEntry
            {
                Bot = bot,
                LastUpdatedTime = Timing.TotalTime
            };
            Entries[bot] = entry;
        }
        return entry;
    }

    public static void UpdateStatus(
        Character bot,
        BotLootState state,
        string statusText,
        bool speak = false,
        bool urgent = false,
        string? targetName = null,
        float? distanceMeters = null)
    {
        var entry = GetOrCreate(bot);
        var stateChanged = entry.State != state;
        var textChanged = !string.Equals(entry.StatusText, statusText, StringComparison.Ordinal);

        entry.State = state;
        entry.StatusText = statusText;
        entry.LastUpdatedTime = Timing.TotalTime;
        if (targetName != null) entry.CurrentTargetName = targetName;
        if (distanceMeters.HasValue) entry.TargetDistanceMeters = distanceMeters.Value;

        if (state == BotLootState.Completed && entry.CompletedAtTime < 0)
        {
            entry.CompletedAtTime = Timing.TotalTime;
        }
        else if (state != BotLootState.Completed)
        {
            entry.CompletedAtTime = -1;
        }

        if (speak || stateChanged)
        {
            TrySpeak(bot, entry, statusText, urgent || stateChanged || (textChanged && state == BotLootState.Retreating));
        }
    }

    public static void ForceSpeak(Character bot, string text, bool urgent = false)
    {
        var entry = GetOrCreate(bot);
        entry.StatusText = text;
        entry.LastUpdatedTime = Timing.TotalTime;
        TrySpeak(bot, entry, text, urgent);
    }

    private static void TrySpeak(Character bot, BotStatusEntry entry, string message, bool urgent)
    {
        if (bot.Removed || bot.IsDead || string.IsNullOrWhiteSpace(message)) return;

        var now = Timing.TotalTime;
        var minInterval = urgent ? MinUrgentSpeakInterval : MinNormalSpeakInterval;
        if (!urgent && string.Equals(entry.LastSpokenText, message, StringComparison.Ordinal) && (now - entry.LastSpeakTime) < 12.0)
        {
            return;
        }
        if ((now - entry.LastSpeakTime) < minInterval)
        {
            return;
        }

        entry.LastSpokenText = message;
        entry.LastSpeakTime = now;

        try
        {
            bot.Speak(message, ChatMessageType.Order, 0f, Identifier.Empty, (float)minInterval);
        }
        catch
        {
#if CLIENT
            // Fallback for single player chat log
            try
            {
                GameMain.GameSession?.CrewManager?.AddSinglePlayerChatMessage(bot.Name, message, ChatMessageType.Order, bot);
            }
            catch
            {
                // Ignore if UI not ready
            }
#endif
        }
    }

    public static IReadOnlyList<BotStatusEntry> GetVisibleEntries()
    {
        var now = Timing.TotalTime;
        var toRemove = new List<Character>();

        foreach (var (bot, entry) in Entries)
        {
            if (bot.Removed || (entry.State == BotLootState.Completed && entry.CompletedAtTime > 0 && (now - entry.CompletedAtTime) > CompletedDisplaySeconds))
            {
                toRemove.Add(bot);
            }
        }

        foreach (var bot in toRemove)
        {
            Entries.Remove(bot);
        }

        return Entries.Values.OrderBy(e => e.Bot.Name).ToList();
    }

    public static void Clear()
    {
        Entries.Clear();
    }
}
