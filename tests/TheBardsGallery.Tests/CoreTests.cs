using TheBardsGallery.Core.Audio;
using TheBardsGallery.Core.Catalog;
using TheBardsGallery.Core.Models;
using TheBardsGallery.Core.Progression;
using TheBardsGallery.Core.Protocol;
using TheBardsGallery.Core.Simulation;
using Xunit;

namespace TheBardsGallery.Tests;

public sealed class CoreTests
{
    [Fact]
    public void Catalog_ContainsCornetAndStarterSongs()
    {
        var cornet = BardCatalog.FindInstrument("cornet");
        Assert.NotNull(cornet);
        Assert.Equal(1, cornet.RequiredLevel);

        var fanfare = BardCatalog.FindSong("wasteland_fanfare");
        Assert.NotNull(fanfare);
        Assert.True(BardCatalog.IsInstrumentCompatible(fanfare, "cornet"));
    }

    [Fact]
    public void Progression_AudienceMultiplierScalesWithDiminishingReturns()
    {
        double solo = BardProgressionRules.CalculateAudienceMultiplier(0, 0);
        double duo = BardProgressionRules.CalculateAudienceMultiplier(1, 0);
        double tavern = BardProgressionRules.CalculateAudienceMultiplier(4, 10);
        double hugeCrowd = BardProgressionRules.CalculateAudienceMultiplier(500, 500);
        double capCrowd = BardProgressionRules.CalculateAudienceMultiplier(1000, 1000);

        Assert.Equal(1.0, solo);
        Assert.True(duo > solo);
        Assert.True(tavern > duo);
        Assert.True(hugeCrowd > tavern);
        Assert.Equal(capCrowd, hugeCrowd); // capped safely
    }

    [Fact]
    public void Progression_DetuneDropsToZeroByLevel50()
    {
        Assert.True(BardProgressionRules.DetuneChance(1, 1) > 0.20);
        Assert.True(BardProgressionRules.DetuneChance(1, 20) <= 0.35);
        Assert.True(BardProgressionRules.DetuneChance(25, 1) < BardProgressionRules.DetuneChance(1, 1));
        Assert.Equal(0.0, BardProgressionRules.DetuneChance(50, 1));
        Assert.Equal(0.0, BardProgressionRules.DetuneChance(99, 1));
    }

    [Fact]
    public void MidiParser_ParsesSingleNoteSmfFormat0()
    {
        byte[] midi =
        [
            (byte)'M', (byte)'T', (byte)'h', (byte)'d', 0, 0, 0, 6,
            0, 0, // format 0
            0, 1, // 1 track
            0x01, 0xE0, // 480 ticks per quarter
            (byte)'M', (byte)'T', (byte)'r', (byte)'k', 0, 0, 0, 13,
            0x00, 0x90, 60, 100, // t=0: NoteOn C4
            0x83, 0x60, 0x80, 60, 0, // delta=480: NoteOff C4
            0x00, 0xFF, 0x2F, 0x00 // End of track
        ];

        var notes = SimpleMidiParser.Parse(midi);
        var note = Assert.Single(notes);
        Assert.Equal(60, note.MidiPitch);
        Assert.Equal(100, note.Velocity);
        Assert.Equal(0.0, note.TimeMs, 1);
        Assert.Equal(500.0, note.DurationMs, 1); // 1 quarter at 120 BPM = 500ms
    }

    [Fact]
    public void MidiParser_TickZeroTempoOverridesDefault120Bpm()
    {
        // Set tempo at tick 0 to 60 BPM (1,000,000 us/quarter = 0x0F4240)
        byte[] midi =
        [
            (byte)'M', (byte)'T', (byte)'h', (byte)'d', 0, 0, 0, 6,
            0, 0, 0, 1, 0x01, 0xE0,
            (byte)'M', (byte)'T', (byte)'r', (byte)'k', 0, 0, 0, 20,
            0x00, 0xFF, 0x51, 0x03, 0x0F, 0x42, 0x40, // tick 0: 60 BPM
            0x00, 0x90, 64, 100,
            0x83, 0x60, 0x80, 64, 0, // 480 ticks = 1000 ms at 60 BPM
            0x00, 0xFF, 0x2F, 0x00
        ];

        var note = Assert.Single(SimpleMidiParser.Parse(midi));
        Assert.Equal(1000.0, note.DurationMs, 1);
    }

    [Fact]
    public void MidiParser_RejectsNegativeTrackLength()
    {
        byte[] midi =
        [
            (byte)'M', (byte)'T', (byte)'h', (byte)'d', 0, 0, 0, 6,
            0, 0, 0, 1, 0x01, 0xE0,
            (byte)'M', (byte)'T', (byte)'r', (byte)'k', 0xFF, 0xFF, 0xFF, 0xF0
        ];

        Assert.Throws<InvalidDataException>(() => SimpleMidiParser.Parse(midi));
    }

    [Fact]
    public void Scheduler_CollectsDueNotesAcrossLoopWrapAndFullStall()
    {
        var notes = new[]
        {
            new NoteEvent(100, 200, 60, 100, 0),
            new NoteEvent(900, 200, 64, 100, 0)
        };

        var wrapDue = PerformanceScheduler.CollectDueNotes(notes, windowStartMs: 850, windowEndMs: 1150, songDurationMs: 1000, isLooping: true);
        Assert.Equal(2, wrapDue.Count);

        var stallDue = PerformanceScheduler.CollectDueNotes(notes, windowStartMs: 200, windowEndMs: 2500, songDurationMs: 1000, isLooping: true);
        Assert.Equal(2, stallDue.Count);
    }

    [Fact]
    public void Scheduler_ApplyDetuneIsDeterministic()
    {
        int a = PerformanceScheduler.ApplyDetune(60, 1.0, 0x00010000);
        int b = PerformanceScheduler.ApplyDetune(60, 1.0, 0x00010000);
        Assert.Equal(a, b);
        Assert.Equal(60, PerformanceScheduler.ApplyDetune(60, 0.0, 0x12345));
    }

    [Fact]
    public void ProtocolCodecs_RoundTripStartStopAndSnapshotV2()
    {
        using var ms = new MemoryStream();
        using (var w = new BinaryWriter(ms, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            BardProtocolCodecs.WriteStart(w, new StartPerformancePayload("char_1", "cornet", "wasteland_fanfare", true));
            BardProtocolCodecs.WriteStop(w, new StopPerformancePayload("char_1"));
            BardProtocolCodecs.WriteActiveSnapshot(w,
            [
                new PerformanceState("char_1", "cornet", "wasteland_fanfare", 1234, true, 10f, 2f, -5f, PerformerLevel: 42)
            ]);
        }

        ms.Position = 0;
        using var r = new BinaryReader(ms);
        var start = BardProtocolCodecs.ReadStart(r);
        Assert.Equal("char_1", start.PerformerId);
        Assert.Equal("cornet", start.InstrumentId);
        Assert.True(start.IsLooping);

        var stop = BardProtocolCodecs.ReadStop(r);
        Assert.Equal("char_1", stop.PerformerId);

        var snap = BardProtocolCodecs.ReadActiveSnapshot(r);
        var perf = Assert.Single(snap);
        Assert.Equal(1234, perf.StartTick);
        Assert.Equal(42, perf.PerformerLevel);
    }

    [Fact]
    public void ProtocolCodecs_RejectsBadSchemaVersionAndCount()
    {
        using var ms = new MemoryStream();
        using (var w = new BinaryWriter(ms, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            w.Write(999);
        }
        ms.Position = 0;
        using (var r = new BinaryReader(ms))
        {
            Assert.Throws<InvalidDataException>(() => BardProtocolCodecs.ReadStart(r));
        }

        using var ms2 = new MemoryStream();
        using (var w = new BinaryWriter(ms2, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            w.Write(BardProtocolCodecs.SchemaVersion);
            w.Write(BardProtocolCodecs.MaxPerformancesPerSnapshot + 10);
        }
        ms2.Position = 0;
        using (var r = new BinaryReader(ms2))
        {
            Assert.Throws<InvalidDataException>(() => BardProtocolCodecs.ReadActiveSnapshot(r));
        }
    }

    [Fact]
    public void SimulationEngine_AwardsMoreXpWithAudienceAndPersistsProgress()
    {
        var engine = new BardSimulationEngine { AwardIntervalTicks = 10, BuffDurationTicks = 20 };

        // Level-gated song fails at Lv 1
        Assert.False(engine.TryStartPerformance("bard_a", "shamisen", "ashlands_anthem", 0, true, 0, 0, 0, out _));

        // Authoritative level override unlocks high-level instrument & song
        Assert.True(engine.TryStartPerformance("bard_pro", "shamisen", "ashlands_anthem", 0, true, 0, 0, 0, out string proErr, performerLevelOverride: 50), proErr);
        Assert.Equal(50, engine.ActivePerformances.First().PerformerLevel);
        engine.StopPerformance("bard_pro");

        Assert.True(engine.TryStartPerformance("bard_a", "cornet", "dust_storm_march", 0, true, 0, 0, 0, out string err), err);
        var outcome = engine.Step(10, (_, _) =>
        [
            new AudienceMember("player_2", true),
            new AudienceMember("player_3", true),
            new AudienceMember("npc_1", false)
        ]);

        var award = Assert.Single(outcome.XpAwards);
        Assert.Equal(2, award.PlayerListeners);
        Assert.Equal(1, award.NpcListeners);
        Assert.True(award.Amount > BardProgressionRules.BaseXpPerAward);
        Assert.Equal(4, outcome.Buffs.Count); // 3 listeners + performer

        string saved = engine.SerializeProgressJson();
        var reloaded = new BardSimulationEngine();
        reloaded.LoadProgressJson(saved);
        Assert.Equal(award.Amount, reloaded.GetOrCreateProgress("bard_a").TotalXp, 4);
        Assert.Equal(3, reloaded.GetOrCreateProgress("bard_a").PeakAudience);

        // Corrupt JSON does not throw
        reloaded.LoadProgressJson("{not-valid-json");
        Assert.Equal(award.Amount, reloaded.GetOrCreateProgress("bard_a").TotalXp, 4);
    }

    [Fact]
    public void SimulationEngine_NonLoopingSongCompletesAndIncrementsCount()
    {
        var engine = new BardSimulationEngine { TicksPerSecond = 15.0 };
        Assert.True(engine.TryStartPerformance("bard_1", "cornet", "wasteland_fanfare", 0, isLooping: false, 0, 0, 0, out string err), err);

        // wasteland_fanfare is 18s -> 270 ticks at 15 Hz
        var outcome = engine.Step(280, (_, _) => []);
        Assert.Single(outcome.FinishedPerformerIds);
        Assert.Empty(engine.ActivePerformances);
        Assert.Equal(1, engine.GetOrCreateProgress("bard_1").TotalPerformancesCompleted);
    }
}
