using System.Text.Json;
using TheBardsGallery.Core.Audio;
using TheBardsGallery.Core.Catalog;
using TheBardsGallery.Core.Models;
using TheBardsGallery.Core.Progression;

namespace TheBardsGallery.Core.Simulation;

/// <summary>
/// Deterministic simulation core for active performances, audience XP rewards,
/// buff refreshes, song unlocks, and save data persistence.
/// </summary>
public sealed class BardSimulationEngine
{
    private static readonly JsonSerializerOptions s_jsonOptions = new() { WriteIndented = false };

    private readonly Dictionary<string, PerformanceState> _active = new(StringComparer.Ordinal);
    private readonly Dictionary<string, BardCharacterProgress> _progress = new(StringComparer.Ordinal);
    private readonly Dictionary<string, InstrumentDefinition> _instruments = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, SongDefinition> _songs = new(StringComparer.OrdinalIgnoreCase);

    public int AwardIntervalTicks { get; set; } = 60; // ~4 seconds at 15 Hz
    public int BuffDurationTicks { get; set; } = 90;  // slightly longer than award interval ("derived")
    public double GlobalXpRate { get; set; } = 1.0;
    public double TicksPerSecond { get; set; } = PerformanceScheduler.DefaultTicksPerSecond;

    public BardSimulationEngine()
    {
        foreach (var inst in BardCatalog.DefaultInstruments) _instruments[inst.Id] = inst;
        foreach (var song in BardCatalog.DefaultSongs) _songs[song.Id] = song;
    }

    public IReadOnlyCollection<PerformanceState> ActivePerformances => _active.Values;
    public IReadOnlyCollection<BardCharacterProgress> AllProgress => _progress.Values;

    public void RegisterCustomSong(SongDefinition song)
    {
        ArgumentNullException.ThrowIfNull(song);
        _songs[song.Id] = song;
    }

    public BardCharacterProgress GetOrCreateProgress(string characterId)
    {
        if (!_progress.TryGetValue(characterId, out var p))
        {
            p = new BardCharacterProgress { CharacterId = characterId };
            _progress[characterId] = p;
        }
        return p;
    }

    public bool TryStartPerformance(
        string performerId,
        string instrumentId,
        string songId,
        long currentTick,
        bool isLooping,
        float x, float y, float z,
        out string error)
    {
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(performerId)) { error = "Invalid performer ID."; return false; }
        if (!_instruments.TryGetValue(instrumentId, out var inst)) { error = $"Unknown instrument '{instrumentId}'."; return false; }
        if (!_songs.TryGetValue(songId, out var song)) { error = $"Unknown song '{songId}'."; return false; }
        if (!BardCatalog.IsInstrumentCompatible(song, inst.Id)) { error = $"'{song.Title}' cannot be played on '{inst.DisplayName}'."; return false; }

        var progress = GetOrCreateProgress(performerId);
        if (!BardProgressionRules.CanPlay(progress.Level, inst, song))
        {
            error = $"Requires Bard level {Math.Max(inst.RequiredLevel, song.RequiredLevel)}.";
            return false;
        }

        _active[performerId] = new PerformanceState(
            PerformerId: performerId,
            InstrumentId: inst.Id,
            SongId: song.Id,
            StartTick: currentTick,
            IsLooping: isLooping && song.IsLoopable,
            PosX: x, PosY: y, PosZ: z,
            LastPlayerListeners: 0,
            LastNpcListeners: 0,
            LastAwardTick: currentTick);

        return true;
    }

    public bool StopPerformance(string performerId) => _active.Remove(performerId);

    public void UpdatePosition(string performerId, float x, float y, float z)
    {
        if (_active.TryGetValue(performerId, out var state))
        {
            _active[performerId] = state with { PosX = x, PosY = y, PosZ = z };
        }
    }

    public TickOutcome Step(
        long currentTick,
        Func<PerformanceState, float, IReadOnlyList<AudienceMember>> getListenersInRadius)
    {
        var buffs = new List<BuffGrant>();
        var awards = new List<XpAward>();
        var finished = new List<string>();

        // Sorted order ensures deterministic evaluation across machines
        foreach (var id in _active.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList())
        {
            var state = _active[id];
            if (!_instruments.TryGetValue(state.InstrumentId, out var inst) ||
                !_songs.TryGetValue(state.SongId, out var song))
            {
                finished.Add(id);
                _active.Remove(id);
                continue;
            }

            if (PerformanceScheduler.IsFinished(state.StartTick, currentTick, song.DurationSeconds, state.IsLooping, TicksPerSecond))
            {
                GetOrCreateProgress(id).TotalPerformancesCompleted++;
                finished.Add(id);
                _active.Remove(id);
                continue;
            }

            if (currentTick - state.LastAwardTick < AwardIntervalTicks) continue;

            var listeners = getListenersInRadius(state, inst.AudibleRadius);
            int playerCount = 0;
            int npcCount = 0;
            var progress = GetOrCreateProgress(id);
            int tier = BardProgressionRules.BuffTierForLevel(progress.Level);

            foreach (var listener in listeners)
            {
                if (listener.IsPlayer) playerCount++;
                else npcCount++;

                buffs.Add(new BuffGrant(listener.CharacterId, inst.BuffEffectId, BuffDurationTicks, tier));
            }

            // Performer also feels the groove
            buffs.Add(new BuffGrant(id, inst.BuffEffectId, BuffDurationTicks, tier));

            int prevLevel = progress.Level;
            double xp = BardProgressionRules.CalculateXpAward(song.DifficultyMultiplier, playerCount, npcCount, GlobalXpRate);
            progress.TotalXp += xp;
            progress.Level = BardProgressionRules.LevelForTotalXp(progress.TotalXp);
            progress.PeakAudience = Math.Max(progress.PeakAudience, playerCount + npcCount);

            awards.Add(new XpAward(id, xp, prevLevel, progress.Level, playerCount, npcCount));

            _active[id] = state with
            {
                LastPlayerListeners = playerCount,
                LastNpcListeners = npcCount,
                LastAwardTick = currentTick
            };
        }

        return new TickOutcome(buffs, awards, finished);
    }

    public string SerializeProgressJson() =>
        JsonSerializer.Serialize(_progress.Values.OrderBy(p => p.CharacterId, StringComparer.Ordinal).ToList(), s_jsonOptions);

    public void LoadProgressJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return;
        var list = JsonSerializer.Deserialize<List<BardCharacterProgress>>(json, s_jsonOptions);
        if (list is null) return;

        _progress.Clear();
        foreach (var item in list)
        {
            if (string.IsNullOrWhiteSpace(item.CharacterId)) continue;
            item.Level = BardProgressionRules.LevelForTotalXp(item.TotalXp);
            _progress[item.CharacterId] = item;
        }
    }
}
