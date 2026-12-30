namespace TheBardsGallery.Core.Models;

public enum InstrumentKind
{
    Cornet = 0,
    Drum = 1,
    Flute = 2,
    Lute = 3,
    Shamisen = 4
}

public sealed record InstrumentDefinition(
    string Id,
    string DisplayName,
    InstrumentKind Kind,
    int RequiredLevel,
    float AudibleRadius,
    string BuffEffectId,
    string BuffDisplayName,
    string SampleFolder,
    string AnimationClipName);

public sealed record SongDefinition(
    string Id,
    string Title,
    int RequiredLevel,
    double DurationSeconds,
    double DifficultyMultiplier,
    bool IsLoopable,
    string[] SupportedInstrumentIds,
    string? RelativeMidiPath = null,
    string? RelativeStemWavPath = null,
    bool IsUserCustom = false);

public sealed record NoteEvent(
    double TimeMs,
    double DurationMs,
    int MidiPitch,
    int Velocity,
    int Channel);

public sealed record AudienceMember(
    string CharacterId,
    bool IsPlayer);

public sealed class BardCharacterProgress
{
    public string CharacterId { get; set; } = string.Empty;
    public int Level { get; set; } = 1;
    public double TotalXp { get; set; }
    public long TotalPerformancesCompleted { get; set; }
    public int PeakAudience { get; set; }
}

public sealed record PerformanceState(
    string PerformerId,
    string InstrumentId,
    string SongId,
    long StartTick,
    bool IsLooping,
    float PosX,
    float PosY,
    float PosZ,
    int PerformerLevel = 1,
    int LastPlayerListeners = 0,
    int LastNpcListeners = 0,
    long LastAwardTick = 0);

public sealed record BuffGrant(
    string TargetCharacterId,
    string EffectId,
    int DurationTicks,
    int Tier);

public sealed record XpAward(
    string PerformerId,
    double Amount,
    int PreviousLevel,
    int NewLevel,
    int PlayerListeners,
    int NpcListeners);

public sealed record TickOutcome(
    IReadOnlyList<BuffGrant> Buffs,
    IReadOnlyList<XpAward> XpAwards,
    IReadOnlyList<string> FinishedPerformerIds);
