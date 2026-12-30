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
        Assert.True(BardProgressionRules.DetuneChance(25, 1) < BardProgressionRules.DetuneChance(1, 1));
        Assert.Equal(0.0, BardProgressionRules.DetuneChance(50, 1));
        Assert.Equal(0.0, BardProgressionRules.DetuneChance(99, 1));
    }

    [Fact]
    public void MidiParser_ParsesSingleNoteSmfFormat0()
    {
        // Minimal SMF Format 0, 1 track, 480 TPQ, 120 BPM default:
        // delta=0 NoteOn ch0 C4(60) vel=100; delta=480 NoteOff ch0 C4(60) vel=0; delta=0 EndOfTrack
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
    public void Scheduler_CollectsDueNotesAcrossLoopWrap()
    {
        var notes = new[]
        {
            new NoteEvent(100, 200, 60, 100, 0),
            new NoteEvent(900, 200, 64, 100, 0)
        };

        var due = PerformanceScheduler.CollectDueNotes(notes, windowStartMs: 850, windowEndMs: 1150, songDurationMs: 1000, isLooping: true);
        Assert.Equal(2, due.Count);
        Assert.Contains(due, n => n.MidiPitch == 64);
        Assert.Contains(due, n => n.MidiPitch == 60);
    }

    [Fact]
    public void ProtocolCodecs_RoundTripStartStopAndSnapshot()
    {
        using var ms = new MemoryStream();
        using (var w = new BinaryWriter(ms, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            BardProtocolCodecs.WriteStart(w, new StartPerformancePayload("char_1", "cornet", "wasteland_fanfare", true));
            BardProtocolCodecs.WriteStop(w, new StopPerformancePayload("char_1"));
            BardProtocolCodecs.WriteActiveSnapshot(w,
            [
                new PerformanceState("char_1", "cornet", "wasteland_fanfare", 1234, true, 10f, 2f, -5f, 3, 2, 1200)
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
        Assert.Equal(10f, perf.PosX);
    }

    [Fact]
    public void SimulationEngine_AwardsMoreXpWithAudienceAndPersistsProgress()
    {
        var engine = new BardSimulationEngine { AwardIntervalTicks = 10, BuffDurationTicks = 20 };

        // Level-gated song should fail at Lv 1
        bool blocked = engine.TryStartPerformance("bard_a", "shamisen", "ashlands_anthem", 0, true, 0, 0, 0, out _);
        Assert.False(blocked);

        // Starter cornet works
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
        var loadedProgress = reloaded.GetOrCreateProgress("bard_a");
        Assert.Equal(award.Amount, loadedProgress.TotalXp, 4);
        Assert.Equal(3, loadedProgress.PeakAudience);
    }
}
