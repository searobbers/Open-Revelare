using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Markup.Xaml.MarkupExtensions;
using OpenRevelare.Core;
using OpenRevelare.Gui.Controls;
using OpenRevelare.Gui.Models;
using OpenRevelare.Gui.Services;
using Calendar = Avalonia.Controls.Calendar;

namespace OpenRevelare.Gui.Views;

/// <summary>Edits the library roll's notes and its canister label.</summary>
public sealed class RollInfoDialog : Window
{
    private sealed record FrameFormat(string Key, string Label, int Capacity);
    private enum Appearance { Text, Library, Custom }

    private static readonly FrameFormat[] SmallFormats =
    [new("135", "常规", 40), new("135 Square", "方格", 40), new("135 Half-frame", "半格", 80), new("135 XPan", "XPan", 20)];
    private static readonly FrameFormat[] MediumFormats =
    [new("120 (645)", "645", 16), new("120 (6x6)", "6×6", 12), new("120 (6x7)", "6×7", 10),
        new("120 (6x9)", "6×9", 8), new("120 (6x12)", "6×12", 6), new("120 (6x17)", "6×17", 4)];
    private static readonly (string Key, string Label)[] FilmTypes =
    [("color-negative", "彩色负片"), ("color-positive", "彩色正片（反转片）"), ("mono-negative", "黑白负片"), ("mono-positive", "黑白正片")];
    private static readonly Avalonia.Media.Geometry ChevronDown = Avalonia.Media.Geometry.Parse("M4 6L8 10L12 6");

    private readonly RollNotes _initial;
    private readonly string _rollTitle;
    private readonly int _count;
    private readonly TextBox _note = Field();
    private readonly TextBlock _filmTypeLabel = Label("", 13, FontWeight.Medium);
    private readonly RollCanisterPreview _preview = new() { Width = 138, Height = 256 };
    private readonly TextBlock _previewTitle = Label("", 14, FontWeight.Bold), _previewFormat = Label("", 10), _previewCount = Label("", 10);
    private readonly TextBlock _capacity = Label("", 10);
    private readonly Panel _formats = new();
    private readonly Border _swatch = new() { Width = 42, Height = 18, CornerRadius = new CornerRadius(9), BorderThickness = new Thickness(1) };
    private readonly Button _place = Action("未设置"), _filmType = Action("未设置"), _pickImage = Action("选择图片…");
    private readonly Button _stockPicker = Action("未设置"), _cameraPicker = Action("未设置");
    private readonly Button[] _gauge, _appearance, _smallFormats, _mediumFormats;
    private string _format, _location, _cameraName, _filmName, _date;
    private Project.RollCanister _canister;
    private Bitmap? _artwork, _libraryArtwork;
    private CanisterCatalog.Stock? _stock;
    private string _filmIso;

    public RollInfoDialog(string rollTitle, RollNotes initial, int frameCount = 0,
        IEnumerable<string?>? cameras = null, string? rollId = null, IEnumerable<string?>? locations = null)
    {
        _initial = initial.Clone();
        _rollTitle = rollTitle;
        _count = frameCount;
        _format = initial.Format;
        _location = initial.Location;
        _cameraName = initial.CameraBody;
        _filmIso = initial.FilmIso;
        _canister = initial.Canister ?? (rollId is null ? new() : FilmIndexCover.FallbackCanister(rollId));
        _artwork = RollCanisterPreview.LoadArtwork(_canister.LabelImage);
        _stock = CanisterCatalog.Find(_canister.LibraryId);
        _libraryArtwork = CanisterCatalog.LoadArtwork(_stock);

        Title = Loc.T("编辑暗盒");
        Width = 820;
        Height = 749;
        MinWidth = 700;
        MinHeight = 520;
        SystemDecorations = SystemDecorations.None;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FontSize = 13;
        Background = Brushes.Transparent;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        _filmName = CanisterCatalog.BrandedName(initial.FilmStock, _canister);
        _date = string.IsNullOrWhiteSpace(initial.DevDate) ? DateText(DateTime.Today) : initial.DevDate;
        _note.Text = initial.RollNote;
        _note.Watermark = Loc.T("添加备注（可选）");
        _note.AcceptsReturn = true;
        _note.TextWrapping = TextWrapping.Wrap;
        _note.TextAlignment = TextAlignment.Right;
        _note.VerticalContentAlignment = VerticalAlignment.Center;
        _note.Background = Brushes.Transparent;
        _note.BorderThickness = new Thickness(1);
        _note.MinHeight = 34;
        _stockPicker.Click += async (_, _) => await ChooseStockAsync();
        _cameraPicker.Click += async (_, _) => await ChooseCameraAsync(cameras ?? []);
        _place.Click += async (_, _) => await ChooseLocationAsync(locations ?? []);
        SetPickerValue(_cameraPicker, "相机", _cameraName);
        SetPickerValue(_place, "拍摄地点", _location);
        _filmType.Flyout = Menu(FilmTypes.Select(type => (Loc.T(type.Label), (Action)(() => SetFilmType(type.Key)))));
        _filmTypeLabel.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension("TextBrush"));
        _filmTypeLabel.VerticalAlignment = VerticalAlignment.Center;
        _filmType.Padding = new Thickness(12, 2, 3, 2);
        var filmTypeValue = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto"), Height = 22 };
        var filmTypeChevron = Chevron();
        filmTypeChevron.Margin = new Thickness(5, 0, 0, 0);
        Grid.SetColumn(filmTypeChevron, 1);
        filmTypeValue.Children.Add(_filmTypeLabel);
        filmTypeValue.Children.Add(filmTypeChevron);
        _filmType.Content = filmTypeValue;

        _gauge = [Segment("135", () => SetFormat(SmallFormats[0].Key), 46),
            Segment("120", () => SetFormat(MediumFormats[0].Key), 46)];
        _appearance = [Segment("文字与颜色", () => SetAppearance(Appearance.Text), 88),
            Segment("图库暗盒", () => SetAppearance(Appearance.Library), 88),
            Segment("自定义图片", () => SetAppearance(Appearance.Custom), 88)];
        _pickImage.Click += async (_, _) => await ChooseImage();

        _smallFormats = SmallFormats.Select(format => Segment(format.Label, () => SetFormat(format.Key), 55)).ToArray();
        _mediumFormats = MediumFormats.Select(format => Segment(format.Label, () => SetFormat(format.Key), 35)).ToArray();
        var smallFormatGroup = SegmentGroup(_smallFormats);
        var mediumFormatGroup = SegmentGroup(_mediumFormats);
        _formats.Children.Add(smallFormatGroup);
        _formats.Children.Add(mediumFormatGroup);

        var form = new StackPanel { Spacing = 18, Margin = new Thickness(16) };
        var specifications = new StackPanel { Spacing = 9 };
        specifications.Children.Add(Row("胶卷规格", SegmentGroup(_gauge)));
        specifications.Children.Add(Row("135 画幅", _formats, out _formatLabel));
        _capacity.Classes.Add("muted");
        _capacity.Margin = new Thickness(0, 3, 0, 4);
        specifications.Children.Add(_capacity);
        form.Children.Add(Section("选择胶片规格", Group(specifications, new Thickness(10, 10, 10, 9))));

        var appearance = new StackPanel { Spacing = 7 };
        appearance.Children.Add(Row("外观", SegmentGroup(_appearance)));
        appearance.Children.Add(_pickImage);
        form.Children.Add(Section("暗盒外观", Group(appearance, new Thickness(10, 6, 10, 10))));

        var info = new StackPanel { Spacing = 10 };
        info.Children.Add(Group(Rows(
            Row("胶片类型", _filmType), Row("胶片型号", _stockPicker),
            Row("相机", _cameraPicker),
            Row("日期", DateField()), Row("拍摄地点", _place), Row("标签颜色", ColorField())),
            new Thickness(10, 0)));
        info.Children.Add(Group(Row("备注", _note), new Thickness(10, 9, 10, 9)));
        form.Children.Add(Section("暗盒信息", info));

        var style = Action("选择暗盒款式");
        style.Flyout = Menu([ (Loc.T("黑色暗盒"), () => SetStyle("black")), (Loc.T("银色暗盒"), () => SetStyle("silver")) ]);
        var connection = Action("定位胶片接口");
        connection.HorizontalAlignment = HorizontalAlignment.Center;
        connection.Click += async (_, _) => await EditConnectionAsync();
        var preview = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(18, 0, 18, 0), Spacing = 7 };
        _preview.HorizontalAlignment = HorizontalAlignment.Center;
        _previewTitle.TextAlignment = _previewFormat.TextAlignment = _previewCount.TextAlignment = TextAlignment.Center;
        _previewTitle.MaxWidth = 238;
        _previewTitle.TextTrimming = TextTrimming.CharacterEllipsis;
        _previewTitle.Margin = new Thickness(0, 6, 0, 0);
        _previewFormat.Classes.Add("muted");
        _previewCount.Classes.Add("muted");
        style.HorizontalAlignment = HorizontalAlignment.Center;
        style.Margin = new Thickness(0, 9, 0, 0);
        foreach (Control child in new Control[] { _preview, _previewTitle, _previewFormat, _previewCount, style, connection })
            preview.Children.Add(child);

        var body = new Grid { ColumnDefinitions = new ColumnDefinitions("34*,66*") };
        var previewCard = Group(preview, new Thickness(8));
        previewCard.Margin = new Thickness(16, 12, 0, 12);
        body.Children.Add(previewCard);
        var scroll = new ScrollViewer { Content = form, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Grid.SetColumn(scroll, 1);
        body.Children.Add(scroll);

        var header = new Border { Padding = new Thickness(16, 12), Child = Label(Title, 20, FontWeight.SemiBold),
            Background = Brushes.Transparent, BorderThickness = new Thickness(0, 0, 0, 1) };
        header.Bind(Border.BorderBrushProperty, new DynamicResourceExtension("BorderSoftBrush"));
        header.PointerPressed += (_, e) => { if (e.GetCurrentPoint(header).Properties.IsLeftButtonPressed) BeginMoveDrag(e); };
        var cancel = Action("取消");
        cancel.IsCancel = true;
        cancel.MinWidth = 64;
        cancel.Click += (_, _) => Close(null);
        var done = Action("完成编辑", true);
        done.IsDefault = true;
        done.MinWidth = 64;
        done.Click += (_, _) => Close(Collect());
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        actions.Children.Add(cancel);
        actions.Children.Add(done);
        var footer = new Border { Padding = new Thickness(16, 12), Child = actions };
        footer.Classes.Add("dialogFooter");
        var layout = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto") };
        layout.Children.Add(header);
        Grid.SetRow(body, 1); layout.Children.Add(body);
        Grid.SetRow(footer, 2); layout.Children.Add(footer);
        var shell = Group(layout, default);
        shell.ClipToBounds = true;
        Content = shell;
        KeyDown += (_, e) => { if (e.Key == Key.Escape && !e.Handled) Close(null); };
        Closed += (_, _) => { _artwork?.Dispose(); _libraryArtwork?.Dispose(); };

        RefreshFormat();
        RefreshPreview();
    }

    private readonly TextBlock _formatLabel;

    private async Task EditConnectionAsync()
    {
        var editor = new CanisterConnectionEditor(_preview, FilmConnectionGuides.From(_canister)) { Height = 424 };
        var dialog = new Window
        {
            Title = Loc.T("定位胶片接口"), Width = 380, SizeToContent = SizeToContent.Height,
            CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        var hint = Label(Loc.T("拖动上下横线对齐片基边缘，拖动竖线调整接缝。"), 13);
        hint.TextWrapping = TextWrapping.Wrap;
        var reset = Action("恢复默认位置");
        reset.Click += (_, _) => editor.Reset();
        var cancel = Action("取消");
        cancel.IsCancel = true;
        cancel.Click += (_, _) => dialog.Close(null);
        var apply = Action("应用位置", true);
        apply.IsDefault = true;
        apply.Click += (_, _) => dialog.Close(editor.Connection);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
        actions.Children.Add(reset);
        actions.Children.Add(cancel);
        actions.Children.Add(apply);
        var content = new StackPanel { Spacing = 10, Margin = new Thickness(18) };
        content.Children.Add(hint);
        content.Children.Add(Group(editor, default));
        content.Children.Add(actions);
        dialog.Content = content;
        dialog.Opened += (_, _) => editor.Focus();
        if (await dialog.ShowDialog<FilmConnectionGuides?>(this) is { } guides)
            _canister = _canister with
            {
                ConnectionX = guides.X, ConnectionY = (guides.Top + guides.Bottom) / 2,
                ConnectionTop = guides.Top, ConnectionBottom = guides.Bottom,
            };
    }

    private void SetFormat(string format)
    {
        _format = format;
        RefreshFormat();
        RefreshPreview();
    }

    private FrameFormat? SelectedFormat => SmallFormats.Concat(MediumFormats)
        .FirstOrDefault(format => string.Equals(format.Key, _format, StringComparison.OrdinalIgnoreCase) ||
            (format == SmallFormats[0] && string.IsNullOrWhiteSpace(_format)));
    private bool Is120 => _format.StartsWith("120", StringComparison.OrdinalIgnoreCase);

    private void RefreshFormat()
    {
        var selected = SelectedFormat;
        Select(_gauge[0], !Is120);
        Select(_gauge[1], Is120);
        _formatLabel.Text = Is120 ? Loc.T("120 画幅") : Loc.T("135 画幅");
        _formats.Children[0].IsVisible = !Is120;
        _formats.Children[1].IsVisible = Is120;
        var definitions = Is120 ? MediumFormats : SmallFormats;
        var buttons = Is120 ? _mediumFormats : _smallFormats;
        for (int i = 0; i < buttons.Length; i++) Select(buttons[i], definitions[i] == selected);
        _capacity.Text = selected is null ? _format : Loc.F($"每卷最多 {selected.Capacity} 张");
    }

    private void SetAppearance(Appearance appearance)
    {
        _canister = _canister with
        {
            UseImage = appearance == Appearance.Custom,
            UseLibraryImage = appearance == Appearance.Library,
        };
        RefreshPreview();
    }

    private async Task ChooseStockAsync()
    {
        string? type = FilmTypes.FirstOrDefault(type => type.Key == _canister.FilmType).Label;
        if (type is null)
        {
            var types = new MenuFlyout();
            foreach (var (key, label) in FilmTypes)
            {
                var item = new MenuItem { Header = Loc.T(label) };
                item.Click += async (_, _) =>
                {
                    types.Hide();
                    SetFilmType(key);
                    await ChooseStockAsync();
                };
                types.Items.Add(item);
            }
            types.ShowAt(_stockPicker);
            return;
        }

        var stocks = CanisterCatalog.Stocks.Where(stock => stock.TypeKey == _canister.FilmType)
            .Select(RollInfoPicker.Entry.ForStock).ToArray();
        var customStocks = Settings.Current.CustomFilmStocks ??= [];
        customStocks.TryGetValue(_canister.FilmType, out var models);
        var custom = RollInfoPicker.Choices((models ?? []).Append(_filmName))
            .Where(choice => !stocks.Any(stock => stock.Name.Equals(choice.Name, StringComparison.OrdinalIgnoreCase)));
        var picker = new RollInfoPicker("选择胶卷型号", "搜索型号、厂商、ISO 或标签", "添加胶片型号", "胶片型号",
            stocks.Concat(custom), _filmName, _stock?.Id, subtitle: Loc.T(type));
        if (await picker.ShowDialog<RollInfoPicker.Entry?>(this) is not { } choice) return;
        if (choice.Stock is { } stock)
        {
            SelectStock(stock);
            return;
        }

        DetachStock();
        _filmName = CanisterCatalog.BrandedName(choice.Name, _canister);
        if (choice.Added)
        {
            if (!customStocks.TryGetValue(_canister.FilmType, out models) || models is null)
                customStocks[_canister.FilmType] = models = [];
            RememberChoice(models, _filmName);
        }
        RefreshPreview();
    }

    private void SetFilmType(string key)
    {
        if (_stock is { } stock && stock.TypeKey != key)
        {
            DetachStock();
            _filmName = "";
        }
        _canister = _canister with { FilmType = key };
        RefreshPreview();
    }

    private async Task ChooseCameraAsync(IEnumerable<string?> cameras)
    {
        var saved = Settings.Current.RollCameras ??= [];
        var devices = (Settings.Current.FilmCameras ?? []).Select(device =>
            string.Join(" ", new[] { device.Make, device.Model }.Where(s => !string.IsNullOrWhiteSpace(s))));
        var picker = new RollInfoPicker("选择相机", "搜索相机", "添加相机", "相机",
            RollInfoPicker.Choices(cameras.Concat(devices).Concat(saved).Append(_cameraName)), _cameraName);
        if (await picker.ShowDialog<RollInfoPicker.Entry?>(this) is not { } choice) return;
        _cameraName = choice.Name;
        if (choice.Added) RememberChoice(saved, _cameraName);
        SetPickerValue(_cameraPicker, "相机", _cameraName);
    }

    private async Task ChooseLocationAsync(IEnumerable<string?> locations)
    {
        var saved = Settings.Current.ShootingLocations ??= [];
        var picker = new RollInfoPicker("选择拍摄地点", "搜索地点或地址", "添加地点", "拍摄地点",
            RollInfoPicker.Choices(locations.Concat(saved).Append(_location)), _location, searchAddresses: true);
        if (await picker.ShowDialog<RollInfoPicker.Entry?>(this) is not { } choice) return;
        _location = choice.Name;
        if (choice.Address is { Length: > 0 } address)
            _location = address.Contains(choice.Name, StringComparison.CurrentCultureIgnoreCase)
                ? address : $"{choice.Name} · {address}";
        if (choice.Added) RememberChoice(saved, _location);
        SetPickerValue(_place, "拍摄地点", _location);
    }

    private static void RememberChoice(List<string> choices, string value)
    {
        if (string.IsNullOrWhiteSpace(value) || choices.Contains(value, StringComparer.OrdinalIgnoreCase)) return;
        choices.Add(value);
        Settings.Save();
    }

    private static void SetPickerValue(Button button, string label, string value)
    {
        string display = string.IsNullOrWhiteSpace(value) ? Loc.T("未设置") : value;
        AutomationProperties.SetName(button, $"{Loc.T(label)}, {display}");
        ToolTip.SetTip(button, display);
        button.Content = new TextBlock
        {
            Text = display, MaxWidth = 230, TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis,
        };
    }

    private void SelectStock(CanisterCatalog.Stock stock)
    {
        var replacement = CanisterCatalog.LoadArtwork(stock);
        _libraryArtwork?.Dispose();
        _libraryArtwork = replacement;
        _stock = stock;
        _canister = _canister with { LibraryId = stock.Id, UseLibraryImage = true, UseImage = false };
        _filmIso = stock.Attrs.Iso?.ToString(CultureInfo.InvariantCulture) ?? "";
        _filmName = stock.DisplayName;
        RefreshPreview();
    }

    private void DetachStock()
    {
        _libraryArtwork?.Dispose();
        _libraryArtwork = null;
        _stock = null;
        _filmIso = _initial.Canister?.LibraryId is null ? _initial.FilmIso : "";
        _canister = _canister with { LibraryId = null, UseLibraryImage = false };
    }

    private void SetStyle(string style)
    {
        _canister = _canister with { Style = style };
        RefreshPreview();
    }

    private void RefreshPreview()
    {
        string name = string.IsNullOrWhiteSpace(_filmName) ? _rollTitle : _filmName;
        _preview.Film = name;
        _preview.Count = _count;
        _preview.Date = ReadDate(_date) is { } date ? date.ToString("yy/MM/dd", CultureInfo.InvariantCulture) : _date;
        _preview.Process = _initial.DevProcess;
        _preview.MediumFormat = Is120;
        _preview.Silver = _canister.Style == "silver";
        _preview.Accent = Color.TryParse(_canister.Color, out var color) ? color : Color.Parse("#C87B35");
        _preview.Artwork = _canister.UseImage ? _artwork : null;
        _preview.LibraryArtwork = _canister.UseLibraryImage ? _libraryArtwork : null;
        _preview.InvalidateVisual();
        _previewTitle.Text = name;
        _previewFormat.Text = SelectedFormat is { } format ? $"{(Is120 ? "120" : "135")} · {Loc.T(format.Label)}" : _format;
        _previewCount.Text = SelectedFormat is { } selected ? Loc.F($"已导入 {_count} / {selected.Capacity} 张") : Loc.F($"已导入 {_count} 张");
        _swatch.Background = new SolidColorBrush(_preview.Accent);
        _swatch.BorderBrush = new SolidColorBrush(Color.FromRgb(225, 164, 104));
        string? label = FilmTypes.FirstOrDefault(type => type.Key == _canister.FilmType).Label;
        _filmTypeLabel.Text = Loc.T(label ?? "未设置");
        AutomationProperties.SetName(_filmType, $"{Loc.T("胶片类型")}, {_filmTypeLabel.Text}");
        SetPickerValue(_stockPicker, "胶片型号", _filmName);
        if (label is null) ToolTip.SetTip(_stockPicker, Loc.T("先选择胶片类型"));
        _appearance[1].IsEnabled = _stock is not null;
        Select(_appearance[0], !_canister.UseImage && !_canister.UseLibraryImage);
        Select(_appearance[1], _canister.UseLibraryImage);
        Select(_appearance[2], _canister.UseImage);
        _pickImage.IsVisible = _canister.UseImage;
        _pickImage.Content = _artwork is null ? Loc.T("选择图片…") : Loc.T("更换图片…");
    }

    private async Task ChooseImage()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Loc.T("选择暗盒标签图片"), FileTypeFilter = [FilePickerFileTypes.ImageAll],
        });
        if (files.Count == 0) return;
        try
        {
            await using var stream = await files[0].OpenReadAsync();
            using var scaled = Bitmap.DecodeToWidth(stream, 384);
            using var buffer = new MemoryStream();
            scaled.Save(buffer);
            if (buffer.Length > 2_000_000) throw new InvalidDataException(Loc.T("标签图片过大"));
            buffer.Position = 0;
            var replacement = new Bitmap(buffer);
            _artwork?.Dispose();
            _artwork = replacement;
            _canister = _canister with { LabelImage = Convert.ToBase64String(buffer.ToArray()), UseImage = true, UseLibraryImage = false };
            RefreshPreview();
        }
        catch (Exception ex)
        {
            await new InfoDialog(Loc.T("无法读取标签图片"), ex.Message).ShowDialog(this);
        }
    }

    private Button DateField()
    {
        var button = Action("");
        var label = new TextBlock { VerticalAlignment = VerticalAlignment.Center, MaxWidth = 230,
            TextTrimming = TextTrimming.CharacterEllipsis };
        button.Content = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 7,
            Children = { label, new Icon { Data = (Avalonia.Media.Geometry)this.FindResource("IcoCalendar")!,
                VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false } },
        };
        UpdateLabel();

        var calendar = new Calendar { SelectionMode = CalendarSelectionMode.SingleDate };
        calendar.Classes.Add("rollDateCalendar");
        AutomationProperties.SetName(calendar, Loc.T("日期"));
        var flyout = new Flyout { Content = calendar, Placement = PlacementMode.BottomEdgeAlignedRight };
        flyout.FlyoutPresenterClasses.Add("rollDateFlyout");
        flyout.Opening += (_, _) =>
        {
            DateTime? selected = ReadDate(_date)?.Date;
            calendar.DisplayMode = CalendarMode.Month;
            calendar.DisplayDate = selected ?? DateTime.Today;
            calendar.SelectedDate = selected;
        };
        flyout.Opened += (_, _) => calendar.Focus();
        calendar.AddHandler(Button.ClickEvent, (_, e) =>
        {
            if (e.Source is CalendarDayButton { DataContext: DateTime date }) ChooseDate(date);
        });
        calendar.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                flyout.Hide();
                button.Focus();
            }
            else if (e.Key is Key.Enter or Key.Space && calendar.DisplayMode == CalendarMode.Month &&
                     calendar.SelectedDate is { } selected)
            {
                e.Handled = true;
                ChooseDate(selected);
            }
        };
        button.Flyout = flyout;
        return button;

        void ChooseDate(DateTime date)
        {
            _date = DateText(date);
            UpdateLabel();
            RefreshPreview();
            flyout.Hide();
            button.Focus();
        }

        void UpdateLabel()
        {
            label.Text = _date;
            AutomationProperties.SetName(button, $"{Loc.T("日期")}, {_date}");
            ToolTip.SetTip(button, _date);
        }
    }

    private static Icon Chevron() => new()
    {
        Data = ChevronDown, VerticalAlignment = VerticalAlignment.Center,
    };

    private static string DateText(DateTime date) => date.ToString("yyyy/MM/dd", CultureInfo.InvariantCulture);

    private static DateTime? ReadDate(string? value) => DateTime.TryParse(value, CultureInfo.InvariantCulture,
        DateTimeStyles.AllowWhiteSpaces, out var date) ? date : null;

    private Control ColorField()
    {
        var button = Action("");
        button.Content = _swatch;
        button.Padding = new Thickness(3);
        button.Bind(Button.BackgroundProperty, new DynamicResourceExtension("Panel2Brush"));
        button.CornerRadius = new CornerRadius(13);
        AutomationProperties.SetName(button, Loc.T("标签颜色"));
        var palette = new WrapPanel { MaxWidth = 200 };
        var flyout = new Flyout { Content = palette };
        foreach (var (hex, name) in new[] { ("#C87B35", "橙色"), ("#E4BB50", "黄色"), ("#B7504E", "红色"),
            ("#67936B", "绿色"), ("#5086A8", "蓝色"), ("#8669A9", "紫色"), ("#B1B1AB", "灰色") })
        {
            var color = Action("");
            color.Width = 25;
            color.Height = 25;
            color.MinHeight = 0;
            color.Margin = new Thickness(2);
            color.Background = Brush(hex);
            AutomationProperties.SetName(color, Loc.T(name));
            color.Click += (_, _) => { _canister = _canister with { Color = hex }; RefreshPreview(); flyout.Hide(); };
            palette.Children.Add(color);
        }
        button.Flyout = flyout;
        return button;
    }

    private static MenuFlyout Menu(IEnumerable<(string Title, Action Run)> options)
    {
        var menu = new MenuFlyout();
        foreach (var (title, run) in options)
        {
            var item = new MenuItem { Header = title };
            item.Click += (_, _) => run();
            menu.Items.Add(item);
        }
        return menu;
    }

    private static SegmentedTrack SegmentGroup(IEnumerable<Button> buttons)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var button in buttons) panel.Children.Add(button);
        var group = new SegmentedTrack { Child = panel };
        group.Classes.Add("canisterTrack");
        return group;
    }

    private static Button Segment(string name, Action run, double width)
    {
        var button = Action(name);
        button.Classes.Add("canisterSegment");
        button.Width = width;
        button.Padding = new Thickness(1, 0);
        button.Click += (_, _) => run();
        return button;
    }

    private static void Select(Button button, bool selected) => button.Classes.Set("selected", selected);

    private static StackPanel Rows(params Control[] rows)
    {
        var panel = new StackPanel();
        foreach (var row in rows)
        {
            if (panel.Children.Count > 0)
            {
                var separator = new Border { Height = 1 };
                separator.Bind(Border.BackgroundProperty, new DynamicResourceExtension("BorderSoftBrush"));
                panel.Children.Add(separator);
            }
            row.MinHeight = 41;
            panel.Children.Add(row);
        }
        return panel;
    }

    private static Grid Row(string text, Control value) => Row(text, value, out _);

    private static Grid Row(string text, Control value, out TextBlock label)
    {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), MinHeight = 26 };
        label = Label(Loc.T(text), 13, FontWeight.Medium);
        label.VerticalAlignment = VerticalAlignment.Center;
        label.Margin = new Thickness(0, 0, 10, 0);
        row.Children.Add(label);
        Grid.SetColumn(value, 1);
        if (value is not Grid and not TextBox) value.HorizontalAlignment = HorizontalAlignment.Right;
        value.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(value);
        return row;
    }

    private static StackPanel Section(string title, Control content)
    {
        var panel = new StackPanel { Spacing = 10 };
        var label = Label(Loc.T(title), 13, FontWeight.Bold);
        label.Margin = new Thickness(10, 0, 0, 0);
        panel.Children.Add(label);
        panel.Children.Add(content);
        return panel;
    }

    private static Border Group(Control child, Thickness padding)
    {
        var border = new Border { Child = child, Padding = padding };
        border.Classes.Add("surface");
        return border;
    }

    private static TextBlock Label(string value, double size, FontWeight weight = FontWeight.Normal) => new()
    { Text = value, FontSize = size, FontWeight = weight };

    private static TextBox Field() => new()
    { Padding = new Thickness(6, 2), MinHeight = 28, VerticalContentAlignment = VerticalAlignment.Center };

    private static Button Action(string label, bool primary = false)
    {
        var button = new Button { Content = Loc.T(label), MinHeight = 28, Padding = new Thickness(11, 3) };
        button.Classes.Add(primary ? "primary" : "outline");
        return button;
    }

    private static IBrush Brush(string color) => new SolidColorBrush(Color.Parse(color));

    private RollNotes Collect()
    {
        var result = MergeVisibleFields(_initial, new()
        {
            CameraBody = _cameraName, FilmStock = _filmName,
            DevDate = _date, Location = _location, RollNote = _note.Text ?? "", Format = _format, Canister = _canister,
        });
        result.FilmIso = _filmIso;
        return result;
    }

    internal static RollNotes MergeVisibleFields(RollNotes initial, RollNotes edited)
    {
        var result = initial.Clone();
        result.CameraBody = edited.CameraBody; result.FilmStock = edited.FilmStock;
        result.DevDate = edited.DevDate; result.Location = edited.Location;
        result.RollNote = edited.RollNote; result.Format = edited.Format;
        result.Canister = edited.Canister ?? initial.Canister;
        return result;
    }
}
