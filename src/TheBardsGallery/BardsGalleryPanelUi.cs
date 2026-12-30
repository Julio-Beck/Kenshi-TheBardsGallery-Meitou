using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Modding;
using TheBardsGallery.Core.Catalog;
using TheBardsGallery.Core.Models;

namespace TheBardsGallery;

/// <summary>
/// Native MeitouUi dock button &amp; draggable window for The Bard's Gallery.
/// Lets the player pick an instrument, pick a song (built-in or custom .mid), toggle loop, and Play/Stop.
/// </summary>
public sealed class BardsGalleryPanelUi
{
    public const string PanelId = "the_bards_gallery_panel";

    private static readonly Vector4 ColourAccent = new(0.95f, 0.86f, 0.62f, 1.0f);
    private static readonly Vector4 ColourMuted = new(0.70f, 0.66f, 0.58f, 1.0f);
    private static readonly Vector4 ColourGood = new(0.32f, 0.88f, 0.48f, 1.0f);

    private readonly ModContext _context;
    private readonly BardsGalleryAudioDirector _audio;

    private int _selectedInstrumentIndex;
    private int _selectedSongIndex;
    private bool _loop = true;

    public BardsGalleryPanelUi(ModContext context, BardsGalleryAudioDirector audio)
    {
        _context = context;
        _audio = audio;
    }

    public void Register()
    {
        var ui = _context.MeitouUi;

        ui.AddNavButton(
            "tbg_bard_nav",
            "BARD",
            isActive: _ => _context.Interface.IsWindowOpen(PanelId),
            onClick: _ => TogglePanel(),
            tooltip: "The Bard's Gallery: Choose an instrument and song to play for nearby players.");

        string screenKey = $"mod:{_context.Id}:{PanelId}";
        ui.AddPanel(
            screenKey,
            new MeitouPanelOptions(
                Title: "The Bard's Gallery",
                Width: 360f,
                Height: 460f,
                Draggable: true,
                Closable: true,
                HoldPause: false),
            draw: DrawPanel);
    }

    private void TogglePanel()
    {
        if (_context.Interface.IsWindowOpen(PanelId)) _context.Interface.CloseWindow(PanelId);
        else _context.Interface.OpenWindow(PanelId);
    }

    private void DrawPanel(MeitouHudContext ctx, IMeitouCanvas ui, UiRect body)
    {
        var instruments = BardCatalog.DefaultInstruments;
        var allSongs = GetAllSongs();

        float pad = 10f;
        float x = body.X + pad;
        float y = body.Y + 8f;
        float w = body.Width - pad * 2f;
        float rowH = 24f;
        float gap = 4f;

        ui.Text("Instruments", x, y, 13f, ColourAccent, false);
        y += 20f;

        for (int i = 0; i < instruments.Count; i++)
        {
            var inst = instruments[i];
            string label = $"{inst.DisplayName} (Lv {inst.RequiredLevel})";
            if (ui.Button($"tbg_inst_{inst.Id}", new UiRect(x, y, w, rowH), label,
                    selected: i == _selectedInstrumentIndex, danger: false, disabled: false,
                    tooltip: $"Audible radius: {inst.AudibleRadius:0} u | Buff: {inst.BuffDisplayName}"))
            {
                _selectedInstrumentIndex = i;
            }
            y += rowH + gap;
        }

        y += 6f;
        ui.Rule(x, y, w, soft: true);
        y += 8f;

        ui.Text($"Songs ({allSongs.Count})", x, y, 13f, ColourAccent, false);
        y += 20f;

        int maxShown = Math.Min(allSongs.Count, 8);
        for (int i = 0; i < maxShown; i++)
        {
            var song = allSongs[i];
            string tag = song.IsUserCustom ? " [MIDI]" : string.Empty;
            string label = $"{song.Title}{tag} (Lv {song.RequiredLevel})";
            if (ui.Button($"tbg_song_{song.Id}", new UiRect(x, y, w, rowH), label,
                    selected: i == _selectedSongIndex, danger: false, disabled: false,
                    tooltip: $"Duration: {song.DurationSeconds:0}s | Difficulty: {song.DifficultyMultiplier:F2}x"))
            {
                _selectedSongIndex = i;
            }
            y += rowH + gap;
        }

        y += 6f;
        ui.Rule(x, y, w, soft: true);
        y += 8f;

        float btnW = (w - gap * 2f) / 3f;
        if (ui.StanceToggle("tbg_loop_btn", new UiRect(x, y, btnW, 28f), _loop ? "Loop: ON" : "Loop: OFF",
                _loop, false, "Repeat the song continuously until stopped."))
        {
            _loop = !_loop;
        }

        var lead = ctx.Lead;
        var chosenInst = instruments[Math.Clamp(_selectedInstrumentIndex, 0, instruments.Count - 1)];
        var chosenSong = allSongs[Math.Clamp(_selectedSongIndex, 0, allSongs.Count - 1)];
        bool hasLead = lead is not null;

        if (ui.Button("tbg_play_btn", new UiRect(x + btnW + gap, y, btnW, 28f), "Play",
                selected: false, danger: false, disabled: !hasLead,
                tooltip: hasLead ? "Start playing for nearby players and NPCs." : "Select a character first."))
        {
            if (lead is not null)
            {
                _context.Enqueue(new StartPerformanceCommand(lead.Id.ToString(), chosenInst.Id, chosenSong.Id, _loop)
                {
                    Tick = _context.Tick
                });
            }
        }

        if (ui.Button("tbg_stop_btn", new UiRect(x + (btnW + gap) * 2f, y, btnW, 28f), "Stop",
                selected: false, danger: true, disabled: !hasLead,
                tooltip: "Stop the selected character's performance."))
        {
            if (lead is not null)
            {
                _context.Enqueue(new StopPerformanceCommand(lead.Id.ToString())
                {
                    Tick = _context.Tick
                });
            }
        }

        y += 36f;
        var extra = ctx.Snapshot?.Extra<ActivePerformancesExtra>();
        if (extra is not null && extra.Performances.Count > 0)
        {
            ui.Text($"Active performances: {extra.Performances.Count}", x, y, 12f, ColourGood, false);
        }
        else if (!hasLead)
        {
            ui.Text("Select a character to perform.", x, y, 12f, ColourMuted, false);
        }
    }

    private List<SongDefinition> GetAllSongs()
    {
        var list = new List<SongDefinition>(BardCatalog.DefaultSongs.Count + _audio.CustomSongs.Count);
        list.AddRange(BardCatalog.DefaultSongs);
        list.AddRange(_audio.CustomSongs);
        return list;
    }
}
