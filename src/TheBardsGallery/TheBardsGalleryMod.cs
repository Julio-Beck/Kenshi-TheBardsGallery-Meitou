using Meitou.Modding;
using Meitou.Simulation;
using TheBardsGallery.Core.Catalog;

namespace TheBardsGallery;

/// <summary>
/// Entry point for The Bard's Gallery MeitouClient code mod (API 11).
/// Connects the pure Core simulation, MIDI parser, MP sync protocol, and audio scheduler
/// to MeitouClient's native skills, status effects, networked commands, snapshot extras, and 3D PostSound.
/// </summary>
public sealed class TheBardsGalleryMod : IMod
{
    public const string ModId = BardCatalog.ModId;

    public void Initialize(ModContext context)
    {
        context.Log($"[{ModId}] Initializing The Bard's Gallery v0.1.0 (instruments={BardCatalog.DefaultInstruments.Count}, songs={BardCatalog.DefaultSongs.Count})");

        // TODO(v0.2): Wire up:
        //  1. context.AddSettings(new BardsGallerySettings())
        //  2. context.AddSkill(new ModSkill("bard", "Music", ...))
        //  3. context.AddStatusEffect(...) for each BardCatalog.DefaultInstruments buff
        //  4. context.RegisterCommand<StartPerformanceCommand>("start", ...)
        //  5. context.RegisterCommand<StopPerformanceCommand>("stop", ...)
        //  6. context.RegisterSnapshotExtra<ActivePerformancesExtra>("active", ...)
        //  7. context.AddSystem("bards-gallery", ...) driving BardSimulationEngine
        //  8. context.AddFrame(...) dispatching 3D PostSound notes & looping clips via PerformanceScheduler
        //  9. MeitouUi panel for picking instrument, song (incl. songs/custom/*.mid), Play/Stop
    }
}
