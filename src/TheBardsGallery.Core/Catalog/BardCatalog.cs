using TheBardsGallery.Core.Models;

namespace TheBardsGallery.Core.Catalog;

/// <summary>
/// Built-in instruments and starter royalty-free song library.
/// User-provided MIDI/WAV songs (e.g. "songs/custom/*.mid") are registered separately at runtime.
/// </summary>
public static class BardCatalog
{
    public const string ModId = "the_bards_gallery";

    public static readonly IReadOnlyList<InstrumentDefinition> DefaultInstruments =
    [
        new InstrumentDefinition(
            Id: "cornet",
            DisplayName: "Cornet",
            Kind: InstrumentKind.Cornet,
            RequiredLevel: 1,
            AudibleRadius: 380f,
            BuffEffectId: $"{ModId}.rallied",
            BuffDisplayName: "Rallied",
            SampleFolder: "audio/cornet",
            AnimationClipName: "bard_play_cornet"),

        new InstrumentDefinition(
            Id: "drum",
            DisplayName: "War Drum",
            Kind: InstrumentKind.Drum,
            RequiredLevel: 1,
            AudibleRadius: 450f,
            BuffEffectId: $"{ModId}.march_tempo",
            BuffDisplayName: "March Tempo",
            SampleFolder: "audio/drum",
            AnimationClipName: "bard_play_drum"),

        new InstrumentDefinition(
            Id: "flute",
            DisplayName: "Reed Flute",
            Kind: InstrumentKind.Flute,
            RequiredLevel: 5,
            AudibleRadius: 320f,
            BuffEffectId: $"{ModId}.calm_breath",
            BuffDisplayName: "Calm Breath",
            SampleFolder: "audio/flute",
            AnimationClipName: "bard_play_flute"),

        new InstrumentDefinition(
            Id: "lute",
            DisplayName: "Desert Lute",
            Kind: InstrumentKind.Lute,
            RequiredLevel: 10,
            AudibleRadius: 350f,
            BuffEffectId: $"{ModId}.tavern_cheer",
            BuffDisplayName: "Tavern Cheer",
            SampleFolder: "audio/lute",
            AnimationClipName: "bard_play_lute"),

        new InstrumentDefinition(
            Id: "shamisen",
            DisplayName: "Ashlands Shamisen",
            Kind: InstrumentKind.Shamisen,
            RequiredLevel: 20,
            AudibleRadius: 400f,
            BuffEffectId: $"{ModId}.keen_focus",
            BuffDisplayName: "Keen Focus",
            SampleFolder: "audio/shamisen",
            AnimationClipName: "bard_play_shamisen")
    ];

    public static readonly IReadOnlyList<SongDefinition> DefaultSongs =
    [
        new SongDefinition(
            Id: "wasteland_fanfare",
            Title: "Wasteland Fanfare",
            RequiredLevel: 1,
            DurationSeconds: 18.0,
            DifficultyMultiplier: 1.0,
            IsLoopable: false,
            SupportedInstrumentIds: ["cornet", "drum"],
            RelativeMidiPath: "songs/wasteland_fanfare.mid"),

        new SongDefinition(
            Id: "dust_storm_march",
            Title: "Dust Storm March",
            RequiredLevel: 1,
            DurationSeconds: 45.0,
            DifficultyMultiplier: 1.1,
            IsLoopable: true,
            SupportedInstrumentIds: ["drum", "cornet"],
            RelativeMidiPath: "songs/dust_storm_march.mid"),

        new SongDefinition(
            Id: "hub_tavern_ballad",
            Title: "Hub Tavern Ballad",
            RequiredLevel: 5,
            DurationSeconds: 60.0,
            DifficultyMultiplier: 1.25,
            IsLoopable: true,
            SupportedInstrumentIds: ["flute", "lute", "cornet"],
            RelativeMidiPath: "songs/hub_tavern_ballad.mid"),

        new SongDefinition(
            Id: "bonefields_lullaby",
            Title: "Bonefields Lullaby",
            RequiredLevel: 10,
            DurationSeconds: 75.0,
            DifficultyMultiplier: 1.4,
            IsLoopable: true,
            SupportedInstrumentIds: ["lute", "flute"],
            RelativeMidiPath: "songs/bonefields_lullaby.mid"),

        new SongDefinition(
            Id: "ashlands_anthem",
            Title: "Ashlands Anthem",
            RequiredLevel: 20,
            DurationSeconds: 90.0,
            DifficultyMultiplier: 1.75,
            IsLoopable: true,
            SupportedInstrumentIds: ["shamisen", "cornet", "drum", "lute", "flute"],
            RelativeMidiPath: "songs/ashlands_anthem.mid")
    ];

    private static readonly Dictionary<string, InstrumentDefinition> s_instrumentsById =
        DefaultInstruments.ToDictionary(i => i.Id, StringComparer.OrdinalIgnoreCase);

    private static readonly Dictionary<string, SongDefinition> s_songsById =
        DefaultSongs.ToDictionary(s => s.Id, StringComparer.OrdinalIgnoreCase);

    public static InstrumentDefinition? FindInstrument(string id) =>
        string.IsNullOrWhiteSpace(id) ? null : s_instrumentsById.GetValueOrDefault(id.Trim());

    public static SongDefinition? FindSong(string id) =>
        string.IsNullOrWhiteSpace(id) ? null : s_songsById.GetValueOrDefault(id.Trim());

    public static bool IsInstrumentCompatible(SongDefinition song, string instrumentId) =>
        song.SupportedInstrumentIds.Length == 0 ||
        song.SupportedInstrumentIds.Contains(instrumentId, StringComparer.OrdinalIgnoreCase);
}
