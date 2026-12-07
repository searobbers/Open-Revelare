using System.Collections.ObjectModel;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using OpenRevelare.Core;
using OpenRevelare.Gui.Models;
using OpenRevelare.Gui.Services;

namespace OpenRevelare.Gui.ViewModels;

/// <summary>
/// One roll as the library shows it: its catalog entry and film strip preview.
///
/// A wrapper rather than properties on <see cref="Catalog.Roll"/> itself, because that type is
/// what gets serialised — putting a Bitmap and change notification in it would drag Avalonia into
/// the on-disk model.
/// </summary>
public sealed partial class RollCard : ObservableObject
{
    public Catalog.Roll? Roll { get; }

    public RollCard(Catalog.Roll? roll) => Roll = roll;

    [ObservableProperty] private Bitmap? _cover;
    internal int CoverLoadVersion { get; set; }

    /// <summary>The preview is still loading or has no usable cache.</summary>
    public bool HasNoCover => Cover is null;

    partial void OnCoverChanged(Bitmap? value) => OnPropertyChanged(nameof(HasNoCover));

    public string Title => Roll?.Title ?? "";
    public string Subtitle => Roll?.Subtitle ?? "";
    public bool Missing => Roll?.Missing ?? false;

    public string Detail => Roll is null ? ""
        : Missing ? Loc.T("文件缺失")
        : Loc.F($"{Roll.FrameCount} 帧 · {Roll.ModifiedAt:yyyy-MM-dd HH:mm}");

    /// <summary>Re-read the title/detail after a rename or a save.</summary>
    public void RefreshText()
    {
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(Subtitle));
        OnPropertyChanged(nameof(Detail));
        OnPropertyChanged(nameof(Missing));
    }
}

/// <summary>One value a roll can have inside a facet, with how many rolls have it.</summary>
public sealed partial class FilterOption : ObservableObject
{
    public string Value { get; }
    public int Count { get; }

    /// <summary>The value and tally announced for the checkbox.</summary>
    public string Label => $"{Value}, {Count}";

    private readonly Action _onToggled;

    [ObservableProperty] private bool _isChecked;

    partial void OnIsCheckedChanged(bool value) => _onToggled();

    public FilterOption(string value, int count, Action onToggled)
    {
        Value = value;
        Count = count;
        _onToggled = onToggled;
    }
}

/// <summary>One filterable column of the catalog — 胶卷, 相机, 年份.</summary>
public sealed partial class FilterFacet : ObservableObject
{
    /// <summary>
    /// The Chinese source string, and this facet's identity: which ticks to restore across a
    /// rebuild is decided by it, and so is the 年份 ordering special case.
    ///
    /// Identity has to be the untranslated string. Keyed on <see cref="Name"/> instead, a facet
    /// would stop matching its own ticks the instant the user switched language — the heading
    /// would still read 胶卷 while the ticks it was holding were filed under "Film".
    /// </summary>
    public string Key { get; }

    /// <summary>Heading as shown. Resolved on read, not stored, so
    /// <see cref="LibraryViewModel"/> only has to re-raise it on a language switch.</summary>
    public string Name => Loc.T(Key);

    /// <summary>Which field of the roll's annotation this facet groups by. Carried on the facet
    /// rather than switched on its name, so adding one is a single line in the table below and
    /// never a second place to edit.</summary>
    internal Func<Catalog.Roll, string> Selector { get; }

    public ObservableCollection<FilterOption> Options { get; } = new();

    public FilterFacet(string key, Func<Catalog.Roll, string> selector)
    {
        Key = key;
        Selector = selector;
    }

    public void RefreshText() => OnPropertyChanged(nameof(Name));
}

/// <summary>One row of the 排序 picker. Wraps the key so the ComboBox has something with a
/// translatable label to bind to; the key itself is what gets persisted.</summary>
public sealed partial class SortOption : ObservableObject
{
    public RollSortKey Key { get; }

    /// <summary>Resolved on read, so a language switch is one re-raise rather than a rebuild.</summary>
    public string Name => Loc.T(_label);

    private readonly string _label;

    public SortOption(RollSortKey key, string label) { Key = key; _label = label; }

    public void RefreshText() => OnPropertyChanged(nameof(Name));
}

/// <summary>
/// The 图库 module: every roll this install knows about, as a list of film strips.
///
/// Deliberately knows nothing about frames. Opening a roll hands its .ncproj to the editing view
/// model, which is the one thing that reads pixels — the library itself never decodes a negative,
/// it reads the cached strip or recovers it from a previously rendered film index.
///
/// Filtering is done over the in-memory catalog, not by querying anything. <see cref="Catalog"/>
/// is already fully loaded — it exists so the roll list can be drawn without opening dozens of
/// project files — so faceting it is a LINQ pass over a few hundred small objects. (NexFilm, which
/// has the same sidebar, does exactly this too: its SQLite is the persistence layer, and the
/// filtering happens on a JavaScript array it loaded at startup.)
/// </summary>
public sealed partial class LibraryViewModel : ObservableObject
{
    /// <summary>
    /// Re-resolve the wall's text after a language switch.
    ///
    /// XAML looks after itself — <see cref="Markup.TExtension"/> binds rather than resolves, so
    /// every literal in LibraryView.axaml repaints on its own. What does not is the text a C#
    /// expression produced: the counts, the facet headings and each card's frame tally all came
    /// out of Loc.T/Loc.F once and stayed. Left alone they are what makes a switch land on a
    /// half-translated wall — 图库 next to "1 rolls", 胶卷 above cards reading "5 frames".
    ///
    /// The subscription is never unhooked because there is nothing to unhook it from: one of
    /// these exists per run, owned by <see cref="MainViewModel.Library"/> for the app's lifetime.
    /// </summary>
    public LibraryViewModel()
    {
        RestoreSort();
        Loc.Changed += RetranslateText;
    }

    private void RetranslateText()
    {
        OnPropertyChanged(nameof(RollCountText));
        OnPropertyChanged(nameof(SortDirectionTip));
        foreach (FilterFacet f in Facets) f.RefreshText();
        foreach (SortOption o in SortOptions) o.RefreshText();
        // _all, not Rolls: a card the filter is hiding right now still has to be right when the
        // filter is cleared, and re-raising a property on a card nobody is drawing costs nothing.
        foreach (RollCard c in _all) c.RefreshText();
    }

    /// <summary>Rolls matching the current filter, in display order.</summary>
    public ObservableCollection<RollCard> Rolls { get; } = new();

    /// <summary>Every roll's card, filtered or not. Held separately so narrowing the filter is a
    /// list rebuild and never a cover re-decode: the cards keep the bitmaps they already own.</summary>
    private readonly List<RollCard> _all = new();

    public ObservableCollection<FilterFacet> Facets { get; } = new();

    // ── 排序 ────────────────────────────────────────────────────────────────────
    //
    // Applied where the shown list is built, over the cards that already exist — reordering is a
    // list rebuild, never a cover re-decode, so switching keys is instant even on a long wall.

    public ObservableCollection<SortOption> SortOptions { get; } =
        new(RollOrder.Keys.Select(k => new SortOption(k.Key, k.Label)));

    /// <summary>Bound to the picker. Setting it re-sorts and remembers the choice.</summary>
    [ObservableProperty] private SortOption? _selectedSort;

    partial void OnSelectedSortChanged(SortOption? value)
    {
        if (value is null || _restoringSort) return;
        Settings.Current.LibrarySortKey = value.Key.ToString();
        Settings.Save();
        ApplyFilter();
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SortDirectionTip))]
    private bool _sortDescending = true;

    /// <summary>Set while the persisted choice is being installed, so restoring it does not write
    /// the settings file straight back out (and does not sort before the cards exist).</summary>
    private bool _restoringSort;

    /// <summary>Flip the direction. A button rather than a second row of "×× (升序)" entries: the
    /// direction is orthogonal to the key, and spelling out the product of the two doubles the
    /// list for nothing.</summary>
    public void ToggleSortDirection()
    {
        SortDescending = !SortDescending;
        Settings.Current.LibrarySortDescending = SortDescending;
        Settings.Save();
        ApplyFilter();
    }

    /// <summary>
    /// What the direction button means for the key in force. "新 → 旧" reads as an order;
    /// "降序" makes the user work out what is大 for a date.
    /// </summary>
    public string SortDirectionTip => (SelectedSort?.Key ?? RollSortKey.ImportedAt) switch
    {
        RollSortKey.Title or RollSortKey.RollNumber =>
            SortDescending ? Loc.T("倒序（Z → A）") : Loc.T("顺序（A → Z）"),
        _ => SortDescending ? Loc.T("新的在前") : Loc.T("旧的在前"),
    };

    /// <summary>Install the persisted sort. Called once, before the first wall is built.</summary>
    private void RestoreSort()
    {
        _restoringSort = true;
        try
        {
            RollSortKey key = RollOrder.Parse(Settings.Current.LibrarySortKey);
            SelectedSort = SortOptions.FirstOrDefault(o => o.Key == key) ?? SortOptions[0];
            SortDescending = Settings.Current.LibrarySortDescending;
        }
        finally { _restoringSort = false; }
    }

    [ObservableProperty] private string _searchText = "";

    partial void OnSearchTextChanged(string value) => ApplyFilter();

    /// <summary>Set while facets are being rebuilt, so restoring the previous ticks does not fire
    /// one filter pass per checkbox.</summary>
    private bool _rebuilding;

    [ObservableProperty]
    private bool _hasActiveFilter;

    [ObservableProperty] private RollCard? _selected;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RollCountText))]
    [NotifyPropertyChangedFor(nameof(HasNoMatches))]
    private bool _isEmpty = true;

    public bool HasNoMatches => !IsEmpty && Rolls.Count == 0;

    /// <summary>Shows the filtered count against the total when a filter is active.</summary>
    public string RollCountText => IsEmpty ? Loc.T("还没有卷")
        : HasActiveFilter ? Loc.F($"{Rolls.Count} / {_all.Count} 卷")
        : Loc.F($"{_all.Count} 卷");

    /// <summary>
    /// Reload from the catalog and decode the covers. The ORDER is applied further down, in
    /// <see cref="ApplyFilter"/>, so that changing it never comes back through here.
    ///
    /// Import time is the default, with newer rolls at the top.
    /// </summary>
    public async Task RefreshAsync()
    {
        List<Catalog.Roll> rolls = Catalog.Rolls.ToList();
        // Resolve legacy entries once from the saved canister before grouping ambiguous models.
        var legacy = rolls.Where(roll => roll.FilmStockSource is null && !roll.Missing).ToArray();
        if (legacy.Length > 0)
        {
            var sources = await Task.Run(() => legacy.Select(roll => ReadSavedNotes(roll)).ToArray());
            bool updated = false;
            for (int i = 0; i < legacy.Length; i++)
            {
                if (sources[i] is not { } notes || legacy[i].FilmStockSource is not null) continue;
                legacy[i].FilmStockSource = Catalog.FilmStockReference.From(notes.Canister);
                updated = true;
            }
            if (updated) Catalog.Save();
            rolls = Catalog.Rolls.ToList();
        }

        foreach (RollCard c in _all) { c.Cover?.Dispose(); c.Cover = null; }
        _all.Clear();

        foreach (Catalog.Roll r in rolls) _all.Add(new RollCard(r));
        IsEmpty = rolls.Count == 0;

        RebuildFacets(rolls);
        ApplyFilter();

        // Covers land one at a time so the wall draws immediately and fills in, rather than
        // waiting on every JPEG before showing anything. Driven off _all, not the filtered view:
        // a card the filter is hiding right now still needs its cover for when it comes back.
        foreach (RollCard card in _all.ToList()) await RefreshCoverAsync(card);
    }

    /// <summary>
    /// Recompute the facet lists from the catalog, preserving whatever was ticked. Values a roll
    /// leaves blank are skipped rather than bucketed under "未填"— an empty film-stock field means
    /// the user has not told us, not that these rolls belong together.
    /// </summary>
    private void RebuildFacets(IReadOnlyList<Catalog.Roll> rolls)
    {
        var ticked = Facets
            .SelectMany(f => f.Options.Where(o => o.IsChecked).Select(o => (f.Key, o.Value)))
            .ToHashSet();

        _rebuilding = true;
        Facets.Clear();
        // Every field of 卷信息 that GROUPS. 卷号 is deliberately absent — it is unique per roll,
        // so a facet built on it is a list of one-item buckets; the search box covers it instead.
        // A facet whose values are all blank adds nothing and is dropped below, so a user who
        // only ever fills in 胶卷 sees one facet rather than seven empty headings.
        //
        // Untranslated on purpose: these are keys, and FilterFacet.Name does the translating.
        foreach (var (key, selector) in new (string, Func<Catalog.Roll, string>)[]
                 {
                     ("画幅", r => r.Format),
                     ("胶卷", FilmStockLabel),
                     ("相机", r => r.CameraBody),
                     ("冲洗店", r => r.DevLab),
                     ("年份", r => Year(r.DevDate)),
                 })
        {
            var facet = new FilterFacet(key, selector);
            IEnumerable<IGrouping<string, Catalog.Roll>> groups = rolls
                .Where(r => !string.IsNullOrWhiteSpace(selector(r)))
                .GroupBy(r => selector(r).Trim(), StringComparer.OrdinalIgnoreCase);
            // Commonest first, because that is the order someone scanning the list wants; 年份
            // is the exception — a chronological axis read out of order is just confusing.
            groups = key == "年份"
                ? groups.OrderByDescending(g => g.Key, StringComparer.Ordinal)
                : groups.OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.CurrentCulture);
            foreach (IGrouping<string, Catalog.Roll> g in groups)
                facet.Options.Add(new FilterOption(g.Key, g.Count(), ApplyFilter)
                {
                    IsChecked = ticked.Contains((key, g.Key)),
                });
            if (facet.Options.Count > 0) Facets.Add(facet);
        }
        _rebuilding = false;
    }

    private static string FilmStockLabel(Catalog.Roll roll) =>
        CanisterCatalog.BrandedName(roll.FilmStock, roll.FilmStockSource?.LibraryId, roll.FilmStockSource?.FilmType);

    /// <summary>The year a 冲洗日期 starts with, or empty when it is not dated. Kept lenient on
    /// purpose: the field is free text, so anything not beginning with four digits simply does not
    /// take part in the year facet rather than becoming a junk bucket.</summary>
    private static string Year(string devDate)
    {
        string s = (devDate ?? "").TrimStart();
        return s.Length >= 4 && s.Take(4).All(char.IsAsciiDigit) ? s[..4] : "";
    }

    /// <summary>Rebuild the visible wall from <see cref="_all"/> under the current facets and
    /// search text. Within a facet the ticks are OR; between facets they are AND — the reading
    /// that makes "Portra 400 + 年份 2024" mean what it looks like.</summary>
    private void ApplyFilter()
    {
        if (_rebuilding) return;

        RollCard? previous = Selected;
        Rolls.Clear();
        RollSortKey key = SelectedSort?.Key ?? RollSortKey.ImportedAt;
        IEnumerable<RollCard> shown = _all
            .Where(Matches)
            .OrderBy(c => c.Roll!, Comparer<Catalog.Roll>.Create(
                (a, b) => RollOrder.Compare(a, b, key, SortDescending)));
        foreach (RollCard card in shown) Rolls.Add(card);

        HasActiveFilter = !string.IsNullOrWhiteSpace(SearchText)
                          || Facets.Any(f => f.Options.Any(o => o.IsChecked));
        OnPropertyChanged(nameof(RollCountText));
        OnPropertyChanged(nameof(HasNoMatches));

        // Keep the selection when it survived the filter; otherwise fall to the first roll so the
        // wall is never left pointing at a card it is no longer showing.
        Selected = previous is not null && Rolls.Contains(previous)
            ? previous
            : Rolls.FirstOrDefault();
    }

    private bool Matches(RollCard card)
    {
        if (card.Roll is not { } roll) return true;

        foreach (FilterFacet facet in Facets)
        {
            var picked = facet.Options.Where(o => o.IsChecked).Select(o => o.Value).ToList();
            if (picked.Count == 0) continue;   // an untouched facet constrains nothing
            string value = facet.Selector(roll).Trim();
            if (!picked.Contains(value, StringComparer.OrdinalIgnoreCase)) return false;
        }

        string query = SearchText.Trim();
        if (query.Length == 0) return true;
        // Search spans every annotation field, including the ones with no facet — 卷号 has no
        // sensible facet but is exactly the sort of thing someone types into a search box.
        return new[]
            {
                roll.Title, roll.RollNumber, roll.FilmStock, FilmStockLabel(roll), roll.CameraBody,
                roll.FilmIso, roll.DevLab, roll.DevProcess, roll.Location, roll.DevDate,
                roll.Format,
            }
            .Any(field => field?.Contains(query, StringComparison.CurrentCultureIgnoreCase) == true);
    }

    /// <summary>Drop every tick and the search box in one go — with three facets it is otherwise
    /// entirely possible to lose track of why the wall is short.</summary>
    public void ClearFilters()
    {
        _rebuilding = true;
        foreach (FilterOption option in Facets.SelectMany(f => f.Options)) option.IsChecked = false;
        _rebuilding = false;
        SearchText = "";   // setter runs ApplyFilter; do it last so one pass covers everything
        ApplyFilter();
    }

    internal Task RefreshCoverAsync(string rollId) => _all.FirstOrDefault(c => c.Roll?.Id == rollId) is { } card
        ? RefreshCoverAsync(card) : Task.CompletedTask;

    /// <summary>Read a strip from cache or build one using the matching full-roll index.</summary>
    public async Task RefreshCoverAsync(RollCard card)
    {
        if (card.Roll is not { } roll || !_all.Contains(card)) return;
        int version = ++card.CoverLoadVersion;
        try
        {
            Bitmap? bmp = await LoadPreviewAsync(SheetStore.PreviewPathFor(roll.Id));
            if (bmp is null)
            {
                string sheetPath = SheetStore.PathFor(roll.Id);
                if (File.Exists(sheetPath) && roll.FrameCount > 0)
                {
                    int frameCount = roll.FrameCount;
                    int[] indices = FilmIndexCover.PickPreviewFrames(Enumerable.Range(0, frameCount), roll.Id);
                    var notes = await SnapshotNotesAsync(roll);
                    ImageBuffer?[]? frames = null;
                    try
                    {
                        frames = await Task.Run(() => FilmIndexCover.ReadCachedFrames(sheetPath, notes.Format, frameCount, indices));
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SixLabors.ImageSharp.ImageFormatException)
                    {
                        // An older strip can still display when its source sheet is unavailable.
                    }
                    if (version != card.CoverLoadVersion || !_all.Contains(card)) return;
                    if (frames is not null)
                        bmp = FilmIndexCover.ComposePreview(frames, indices, notes, roll.Id, frameCount, SheetStore.PreviewWidth);
                }
                bmp ??= await LoadPreviewAsync(SheetStore.PreviousPreviewPathFor(roll.Id));
                bmp ??= await LoadPreviewAsync(SheetStore.OlderPreviewPathFor(roll.Id));
            }
            if (bmp is null) return;
            if (version != card.CoverLoadVersion || !_all.Contains(card)) { bmp.Dispose(); return; }
            Bitmap? previous = card.Cover;
            card.Cover = bmp;
            previous?.Dispose();
        }
        catch { /* unreadable cover → card keeps its blank frame */ }
    }

    private static Task<Bitmap?> LoadPreviewAsync(string path) => !File.Exists(path) ? Task.FromResult<Bitmap?>(null)
        : Task.Run<Bitmap?>(() =>
        {
            try { return new Bitmap(path); }
            catch { return null; }
        });

    internal async Task ExportFilmIndexAsync(Catalog.Roll roll, string target)
    {
        string source = SheetStore.PathFor(roll.Id);
        int frameCount = roll.FrameCount;
        RollNotes notes = await SnapshotNotesAsync(roll);
        var frames = await Task.Run(() => FilmIndexCover.ReadCachedFrames(
            source, notes.Format, frameCount, Enumerable.Range(0, frameCount).ToArray()));
        if (frames is null)
            throw new InvalidDataException(Loc.T("这一卷还没有生成过印样封面。打开它一次，封面会自动生成。"));

        using var composed = FilmIndexCover.Compose(frames, notes, roll.Id, SheetStore.MaxLong, exporting: true);
        ImageBuffer sheet = SheetComposer.ToBuffer(composed);
        await Task.Run(() => JpegIO.ExportJpeg(sheet, target, quality: 92));
    }

    private Task<RollNotes> SnapshotNotesAsync(Catalog.Roll roll) => LiveNotesFor?.Invoke(roll.Id) is { } live
        ? Task.FromResult(live.Clone())
        : Task.Run(() => ReadSavedNotes(roll) ?? new RollNotes
        {
            Format = roll.Format, FilmStock = roll.FilmStock, DevProcess = roll.DevProcess, DevDate = roll.DevDate,
        });

    /// <summary>
    /// Hands back the LIVE notes object when the given roll is the one currently open for editing.
    /// Supplied by <see cref="MainViewModel"/>. Without it, editing an open roll's info would
    /// write the project file behind the editor's back and be overwritten by the next autosave.
    /// </summary>
    public Func<string, RollNotes?>? LiveNotesFor;

    /// <summary>Read a roll's annotation — from the running editor if that roll is open, else out
    /// of its project file.</summary>
    public RollNotes? LoadNotes(RollCard card)
    {
        if (card.Roll is not { } roll) return null;
        if (LiveNotesFor?.Invoke(roll.Id) is { } live) return live;
        return ReadSavedNotes(roll);
    }

    private static RollNotes? ReadSavedNotes(Catalog.Roll roll)
    {
        try
        {
            Project.RollMeta m = Project.Load(roll.ProjectPath).Meta;
            return new RollNotes
            {
                CameraBody = m.CameraBody, FilmStock = m.FilmStock, FilmIso = m.FilmIso,
                RollNumber = m.RollNumber, DevLab = m.DevLab, DevProcess = m.DevProcess,
                DevDate = m.DevDate, Location = m.Location, RollNote = m.RollNote,
                Format = m.Format, Canister = m.Canister,
            };
        }
        catch { return null; }
    }

    /// <summary>Write a roll's annotation back, and refresh what the wall shows of it.</summary>
    public string? SaveNotes(RollCard card, RollNotes edited)
    {
        if (card.Roll is not { } roll) return null;
        try
        {
            if (LiveNotesFor?.Invoke(roll.Id) is { } live)
            {
                // The editor owns the file while a roll is open; changing its notes dirties the
                // roll, so the autosave writes them (and redraws the cover) on the next pause.
                live.CameraBody = edited.CameraBody; live.FilmStock = edited.FilmStock;
                live.FilmIso = edited.FilmIso; live.RollNumber = edited.RollNumber;
                live.DevLab = edited.DevLab; live.DevProcess = edited.DevProcess;
                live.DevDate = edited.DevDate; live.Location = edited.Location;
                live.RollNote = edited.RollNote; live.Format = edited.Format;
                live.Canister = edited.Canister;
            }
            else
            {
                Project.Data d = Project.Load(roll.ProjectPath);
                d.Meta.CameraBody = edited.CameraBody; d.Meta.FilmStock = edited.FilmStock;
                d.Meta.FilmIso = edited.FilmIso; d.Meta.RollNumber = edited.RollNumber;
                d.Meta.DevLab = edited.DevLab; d.Meta.DevProcess = edited.DevProcess;
                d.Meta.DevDate = edited.DevDate; d.Meta.Location = edited.Location;
                d.Meta.RollNote = edited.RollNote; d.Meta.Format = edited.Format;
                d.Meta.Canister = edited.Canister;
                Project.Save(roll.ProjectPath, d);
            }

            roll.CameraBody = edited.CameraBody; roll.FilmStock = edited.FilmStock;
            roll.FilmStockSource = Catalog.FilmStockReference.From(edited.Canister);
            roll.RollNumber = edited.RollNumber; roll.DevDate = edited.DevDate;
            roll.FilmIso = edited.FilmIso; roll.DevLab = edited.DevLab;
            roll.DevProcess = edited.DevProcess; roll.Location = edited.Location;
            roll.Format = edited.Format;
            Catalog.Upsert(roll);
            SheetStore.DeletePreview(roll.Id);
            card.RefreshText();
            // Editing 卷信息 changes what the sidebar can offer, so the facets are recounted here —
            // otherwise a film stock just typed does not exist as a filter until the library is
            // reopened, which reads as the filter being broken.
            RebuildFacets(_all.Select(c => c.Roll).OfType<Catalog.Roll>().ToList());
            ApplyFilter();
            return null;
        }
        catch (Exception ex) { return Loc.T("保存卷信息失败：") + ex.Message; }
    }

    /// <summary>Rename a roll: the catalog title and the project file's name, nothing else. The
    /// source images keep their names, and so does the roll NUMBER — that one is printed on the
    /// contact sheet and means something to the user.</summary>
    public string? Rename(RollCard card, string newTitle)
    {
        if (card.Roll is not { } roll) return null;
        string clean = Catalog.Sanitize(newTitle).Trim();
        if (clean.Length == 0) return Loc.T("卷名不能为空");
        if (clean == roll.Title) return null;

        try
        {
            Catalog.Rename(roll, clean);
            card.RefreshText();
            return null;
        }
        catch (Exception ex) { return Loc.T("重命名失败：") + ex.Message; }
    }

    /// <summary>Forget a roll. <paramref name="deleteProject"/> also removes its .ncproj — i.e.
    /// the edit itself — which is why the caller confirms it separately.</summary>
    public void Remove(RollCard card, bool deleteProject)
    {
        if (card.Roll is not { } roll) return;
        if (deleteProject)
        {
            try { File.Delete(roll.ProjectPath); } catch { /* already gone */ }
        }
        SheetStore.Delete(roll.Id);
        Catalog.Remove(roll.Id);
        _all.Remove(card);
        Bitmap? cover = card.Cover;
        card.Cover = null;
        cover?.Dispose();
        IsEmpty = _all.Count == 0;
        RebuildFacets(_all.Select(c => c.Roll).OfType<Catalog.Roll>().ToList());
        ApplyFilter();
    }
}
