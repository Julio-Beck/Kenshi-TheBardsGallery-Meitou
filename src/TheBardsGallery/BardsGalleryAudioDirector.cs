using System.Numerics;
using Meitou.Modding;
using TheBardsGallery.Core.Audio;
using TheBardsGallery.Core.Catalog;
using TheBardsGallery.Core.Models;
using TheBardsGallery.Core.Progression;

namespace TheBardsGallery;

/// <summary>
/// Client-side frame audio director: reads active performances from WorldSnapshot,
/// loads custom MIDI songs from songs/custom/, schedules notes deterministically by StartTick,
/// and posts 3D positional loose .wav samples through MeitouClient's native PostSound API.
/// </summary>
public sealed class BardsGalleryAudioDirector
{
    private readonly ModContext _context;
    private readonly BardsGallerySettings _settings;
    private readonly Dictionary<string, IReadOnlyList<NoteEvent>> _midiCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, double> _lastElapsedMsByPerformer = new(StringComparer.Ordinal);
    private readonly List<SongDefinition> _customSongs = [];

    public IReadOnlyList<SongDefinition> CustomSongs => _customSongs;

    public BardsGalleryAudioDirector(ModContext context, BardsGallerySettings settings)
    {
        _context = context;
        _settings = settings;
    }

    public void ScanCustomSongs()
    {
        _customSongs.Clear();
        string customDir = Path.Combine(_context.Folder, "songs", "custom");
        if (!Directory.Exists(customDir)) return;

        foreach (string file in Directory.EnumerateFiles(customDir, "*.mid", SearchOption.TopDirectoryOnly)
                     .OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                string fileName = Path.GetFileNameWithoutExtension(file);
                string id = "custom_" + SanitizeId(fileName);
                byte[] bytes = File.ReadAllBytes(file);
                var notes = SimpleMidiParser.Parse(bytes);
                double durationSec = notes.Count == 0
                    ? 10.0
                    : Math.Max(1.0, (notes[^1].TimeMs + notes[^1].DurationMs) / 1000.0);

                _midiCache[id] = notes;
                _customSongs.Add(new SongDefinition(
                    Id: id,
                    Title: fileName,
                    RequiredLevel: 1,
                    DurationSeconds: durationSec,
                    DifficultyMultiplier: 1.0,
                    IsLoopable: true,
                    SupportedInstrumentIds: [],
                    RelativeMidiPath: Path.Combine("songs", "custom", Path.GetFileName(file)),
                    IsUserCustom: true));
            }
            catch (Exception ex)
            {
                _context.LogError($"[{BardCatalog.ModId}] Failed to load custom MIDI '{file}': {ex.Message}");
            }
        }
    }

    public void UpdateFrame(ActivePerformancesExtra? extra)
    {
        if (extra is null || extra.Performances.Count == 0)
        {
            _lastElapsedMsByPerformer.Clear();
            return;
        }

        float volume = Math.Clamp(_settings.MasterVolume, 0f, 4f);
        if (volume <= 0.001f) return;

        var activeIds = new HashSet<string>(StringComparer.Ordinal);

        foreach (var perf in extra.Performances)
        {
            activeIds.Add(perf.PerformerId);

            var inst = BardCatalog.FindInstrument(perf.InstrumentId);
            var song = FindSong(perf.SongId);
            if (inst is null || song is null) continue;
            if (song.IsUserCustom && !_settings.EnableCustomSongs) continue;

            double durationMs = Math.Max(100.0, song.DurationSeconds * 1000.0);
            double currentMs = PerformanceScheduler.ElapsedSongMs(
                perf.StartTick,
                extra.ServerTick,
                durationMs,
                perf.IsLooping);

            if (!_lastElapsedMsByPerformer.TryGetValue(perf.PerformerId, out double prevMs))
            {
                // First time seeing this performance (including late-join): start from current position without burst
                _lastElapsedMsByPerformer[perf.PerformerId] = currentMs;
                continue;
            }

            if (Math.Abs(currentMs - prevMs) < 0.5) continue;

            var notes = GetOrLoadNotes(song);
            if (notes is null || notes.Count == 0)
            {
                _lastElapsedMsByPerformer[perf.PerformerId] = currentMs;
                continue;
            }

            double windowEnd = currentMs < prevMs && perf.IsLooping ? prevMs + (durationMs - prevMs) + currentMs : currentMs;
            var due = PerformanceScheduler.CollectDueNotes(notes, prevMs, windowEnd, durationMs, perf.IsLooping);
            var pos = new Vector3(perf.PosX, perf.PosY, perf.PosZ);

            foreach (var note in due)
            {
                int pitch = note.MidiPitch;
                if (_settings.EnableDetuneAtLowLevel)
                {
                    uint seed = unchecked((uint)(extra.ServerTick * 2654435761u) ^ (uint)pitch ^ (uint)perf.PerformerId.GetHashCode());
                    pitch = PerformanceScheduler.ApplyDetune(pitch, BardProgressionRules.DetuneChance(1, inst.RequiredLevel), seed);
                }

                string? samplePath = ResolveNoteSamplePath(inst, pitch);
                if (samplePath is null) continue;

                float noteVol = Math.Clamp(volume * (note.Velocity / 127f), 0f, 4f);
                _context.PostSound(samplePath, EffectAnchor.At(pos), out _, noteVol);
            }

            _lastElapsedMsByPerformer[perf.PerformerId] = currentMs;
        }

        // Remove stale entries
        if (_lastElapsedMsByPerformer.Count > activeIds.Count)
        {
            foreach (string key in _lastElapsedMsByPerformer.Keys.Where(k => !activeIds.Contains(k)).ToList())
            {
                _lastElapsedMsByPerformer.Remove(key);
            }
        }
    }

    private SongDefinition? FindSong(string songId)
    {
        var builtIn = BardCatalog.FindSong(songId);
        if (builtIn is not null) return builtIn;
        return _customSongs.FirstOrDefault(s => string.Equals(s.Id, songId, StringComparison.OrdinalIgnoreCase));
    }

    private IReadOnlyList<NoteEvent>? GetOrLoadNotes(SongDefinition song)
    {
        if (_midiCache.TryGetValue(song.Id, out var cached)) return cached;
        if (string.IsNullOrWhiteSpace(song.RelativeMidiPath)) return null;

        string fullPath = Path.Combine(_context.Folder, song.RelativeMidiPath);
        if (!File.Exists(fullPath)) return null;

        try
        {
            var notes = SimpleMidiParser.Parse(File.ReadAllBytes(fullPath));
            _midiCache[song.Id] = notes;
            return notes;
        }
        catch (Exception ex)
        {
            _context.LogError($"[{BardCatalog.ModId}] Failed to parse MIDI '{song.RelativeMidiPath}': {ex.Message}");
            _midiCache[song.Id] = [];
            return [];
        }
    }

    private string? ResolveNoteSamplePath(InstrumentDefinition inst, int midiPitch)
    {
        string noteName = MidiPitchToNoteName(midiPitch);
        string relative = Path.Combine(inst.SampleFolder, $"{noteName}.wav").Replace('\\', '/');
        if (File.Exists(Path.Combine(_context.Folder, relative))) return relative;

        // Fallback to a single default sample per instrument if full chromatic bank is not installed yet
        string fallback = Path.Combine(inst.SampleFolder, "default.wav").Replace('\\', '/');
        if (File.Exists(Path.Combine(_context.Folder, fallback))) return fallback;

        return null;
    }

    private static string MidiPitchToNoteName(int pitch)
    {
        ReadOnlySpan<string> names = ["C", "Cs", "D", "Ds", "E", "F", "Fs", "G", "Gs", "A", "As", "B"];
        int octave = (pitch / 12) - 1;
        return $"{names[pitch % 12]}{octave}";
    }

    private static string SanitizeId(string raw)
    {
        Span<char> buffer = stackalloc char[Math.Min(raw.Length, 40)];
        int len = 0;
        foreach (char ch in raw)
        {
            if (len >= buffer.Length) break;
            buffer[len++] = char.IsAsciiLetterOrDigit(ch) ? char.ToLowerInvariant(ch) : '_';
        }
        return len == 0 ? "song" : new string(buffer[..len]);
    }
}
