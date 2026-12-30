using Meitou.Modding;

namespace TheBardsGallery;

/// <summary>
/// Mod settings exposed in Settings -&gt; Mods -&gt; The Bard's Gallery.
/// UI/audio preferences stay local; gameplay rates are kept on the simulation side.
/// </summary>
public sealed class BardsGallerySettings
{
    public const string AudioSubGroup = "Audio";
    public const string GameplaySubGroup = "Gameplay";

    [Setting("Master instrument volume", SubGroup = AudioSubGroup, Header = true, Min = 0.0f, Max = 4.0f, Step = 0.1f,
        Hint = "Scales loose .wav instrument playback played through PostSound (SFX bus).")]
    public float MasterVolume { get; set; } = 1.0f;

    [Setting("Play custom songs from songs/custom/", SubGroup = AudioSubGroup)]
    public bool EnableCustomSongs { get; set; } = true;

    [Setting("Enable low-level detune comedy", SubGroup = AudioSubGroup,
        Hint = "At low Bard skill, notes have a small chance to slip by +/- 1 semitone.")]
    public bool EnableDetuneAtLowLevel { get; set; } = true;

    [Setting("XP rate multiplier", SubGroup = GameplaySubGroup, Header = true, Min = 0.1f, Max = 5.0f, Step = 0.1f)]
    public float XpRate { get; set; } = 1.0f;

    [Setting("Award interval (sim ticks)", SubGroup = GameplaySubGroup, Min = 30, Max = 300, Step = 15,
        Hint = "At 15 Hz dedicated-server cadence, 60 ticks is ~4 seconds.")]
    public int AwardIntervalTicks { get; set; } = 60;

    [Setting("Stop performance when moving", SubGroup = GameplaySubGroup)]
    public bool StopOnMove { get; set; } = false;
}
