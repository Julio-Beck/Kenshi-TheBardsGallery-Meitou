using TheBardsGallery.Core.Models;

namespace TheBardsGallery.Core.Progression;

/// <summary>
/// Pure progression rules: level curve, audience XP bonus with diminishing returns,
/// buff tier scaling, and low-level detune chance.
/// </summary>
public static class BardProgressionRules
{
    public const int MinLevel = 1;
    public const int MaxLevel = 100;
    public const double BaseXpPerAward = 4.0;
    public const double PlayerListenerWeight = 1.5;
    public const double NpcListenerWeight = 0.5;
    public const double MaxWeightedAudience = 31.0;

    /// <summary>
    /// Total cumulative XP required to reach a given level (Lv 1 = 0 XP).
    /// </summary>
    public static double XpRequiredForLevel(int level)
    {
        if (level <= MinLevel) return 0.0;
        int clamped = Math.Min(level, MaxLevel);
        double delta = clamped - 1;
        return 50.0 * delta * delta + 25.0 * delta;
    }

    public static int LevelForTotalXp(double totalXp)
    {
        if (totalXp <= 0.0) return MinLevel;

        int level = MinLevel;
        while (level < MaxLevel && totalXp >= XpRequiredForLevel(level + 1))
        {
            level++;
        }

        return level;
    }

    public static double CalculateAudienceMultiplier(int playerListeners, int npcListeners)
    {
        int players = Math.Max(0, playerListeners);
        int npcs = Math.Max(0, npcListeners);
        double weighted = Math.Min(players * PlayerListenerWeight + npcs * NpcListenerWeight, MaxWeightedAudience);
        return 1.0 + Math.Log2(1.0 + weighted);
    }

    public static double CalculateXpAward(
        double songDifficultyMultiplier,
        int playerListeners,
        int npcListeners,
        double globalXpRate = 1.0)
    {
        if (songDifficultyMultiplier <= 0.0 || globalXpRate <= 0.0) return 0.0;
        return BaseXpPerAward * songDifficultyMultiplier * CalculateAudienceMultiplier(playerListeners, npcListeners) * globalXpRate;
    }

    public static bool CanPlay(int currentLevel, InstrumentDefinition instrument, SongDefinition song) =>
        currentLevel >= instrument.RequiredLevel && currentLevel >= song.RequiredLevel;

    /// <summary>
    /// Buff tier (1..4) scales smoothly with bard skill level.
    /// </summary>
    public static int BuffTierForLevel(int level) => level switch
    {
        >= 60 => 4,
        >= 35 => 3,
        >= 15 => 2,
        _ => 1
    };

    /// <summary>
    /// Probability [0..0.30] that a note slips by +/- 1 semitone at low skill levels.
    /// Drops linearly to 0% by level 50.
    /// </summary>
    public static double DetuneChance(int level, int requiredLevel)
    {
        if (level >= 50) return 0.0;
        double baseChance = 0.25 * (1.0 - Math.Clamp(level - 1, 0, 49) / 49.0);
        if (level < requiredLevel) baseChance = Math.Min(0.35, baseChance + 0.10);
        return baseChance;
    }
}
