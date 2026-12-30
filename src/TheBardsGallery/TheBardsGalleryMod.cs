using Meitou.Data.Gameplay.Bodies;
using Meitou.Modding;
using Meitou.Simulation;
using Meitou.Simulation.Bodies;
using TheBardsGallery.Core.Catalog;
using TheBardsGallery.Core.Models;

namespace TheBardsGallery;

/// <summary>
/// Entry point for The Bard's Gallery MeitouClient code mod (API 11).
/// Connects the pure Core simulation, MIDI parser, MP sync protocol, and audio scheduler
/// to MeitouClient's native skills, status effects, networked commands, snapshot extras, and 3D PostSound.
/// </summary>
public sealed class TheBardsGalleryMod : IMod
{
    public const string ModId = BardCatalog.ModId;
    public const string Version = "0.1.0";

    public void Initialize(ModContext context)
    {
        var settings = new BardsGallerySettings();
        context.AddSettings(settings);

        // 1. Register Music/Bard skill on the character sheet
        var bardSkill = new ModSkill("bard_music", "Music", SkillColumn.Sciences)
        {
            Description = "Skill at playing musical instruments for nearby allies and townsfolk.",
            Affects =
            [
                "Unlocks higher-level instruments and songs",
                "Improves buff tier granted to listeners",
                "Reduces chance of off-key notes at low levels"
            ],
            Group = "Bard"
        };
        context.AddSkill(bardSkill);

        // 2. Register buff StatusEffects with real gameplay Terms for each instrument
        var buffEffects = new Dictionary<string, StatusEffect>(StringComparer.Ordinal);
        foreach (var inst in BardCatalog.DefaultInstruments)
        {
            var effect = new StatusEffect(inst.BuffEffectId, inst.BuffDisplayName)
            {
                Description = $"Inspired by the sound of a {inst.DisplayName}.",
                Tone = StatusEffectTone.Good,
                Stacking = StatusEffectStacking.Refresh,
                MaxStacks = 4,
                Tags = ["derived", "music"],
                Terms = BuildBuffTerms(inst.Kind)
            };
            context.AddStatusEffect(effect);
            buffEffects[inst.BuffEffectId] = effect;
        }

        // 3. Register networked MP commands (client -> server) with seat/faction authorization predicate
        context.RegisterCommand("start", new StartPerformanceCommandCodec(),
            (world, cmd) => BardsGallerySystem.CanSeatControlCharacter(world, cmd, cmd.PerformerId));
        context.RegisterCommand("stop", new StopPerformanceCommandCodec(),
            (world, cmd) => BardsGallerySystem.CanSeatControlCharacter(world, cmd, cmd.PerformerId));
        context.RegisterSnapshotExtra("active", new ActivePerformancesExtraCodec());

        // 4. Scan custom user MIDI files (e.g. songs/custom/*.mid)
        var audio = new BardsGalleryAudioDirector(context, settings);
        audio.ScanCustomSongs();

        // 5. Register simulation system
        context.AddSystem("bards-gallery", _ =>
            new BardsGallerySystem(settings, bardSkill, buffEffects, audio.CustomSongs, line => context.Log(line)),
            SystemAnchor.AfterPart(StandardParts.Combat));

        // 6. Client-side 3D audio playback loop
        context.AddFrame(frame =>
        {
            var extra = frame.Snapshot?.Extra<ActivePerformancesExtra>();
            audio.UpdateFrame(extra);
        });

        // 7. Native MeitouUi dock button & window
        var ui = new BardsGalleryPanelUi(context, audio);
        ui.Register();

        context.Log($"[{ModId}] Initialized v{Version} (instruments={BardCatalog.DefaultInstruments.Count}, builtInSongs={BardCatalog.DefaultSongs.Count}, customSongs={audio.CustomSongs.Count})");
    }

    private static IReadOnlyList<StatusEffectTerm> BuildBuffTerms(InstrumentKind kind) => kind switch
    {
        InstrumentKind.Cornet =>
        [
            new StatusEffectTerm(ModifierTarget.Of(StatsEnumerated.Strength), ModifierOp.Add, 2f),
            new StatusEffectTerm(ModifierTarget.Of(StatsEnumerated.Toughness), ModifierOp.Add, 1f)
        ],
        InstrumentKind.Drum =>
        [
            new StatusEffectTerm(ModifierTarget.Of(StatsEnumerated.Athletics), ModifierOp.Add, 3f)
        ],
        InstrumentKind.Flute =>
        [
            new StatusEffectTerm(ModifierTarget.Of(StatsEnumerated.Perception), ModifierOp.Add, 2f)
        ],
        InstrumentKind.Lute =>
        [
            new StatusEffectTerm(ModifierTarget.Of(StatsEnumerated.Labouring), ModifierOp.Add, 3f)
        ],
        InstrumentKind.Shamisen =>
        [
            new StatusEffectTerm(ModifierTarget.Of(StatsEnumerated.Dexterity), ModifierOp.Add, 3f)
        ],
        _ => []
    };
}
