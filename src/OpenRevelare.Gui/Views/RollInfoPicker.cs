using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.VisualTree;
using OpenRevelare.Gui.Services;
using OpenRevelare.Presentation.MacOS;

namespace OpenRevelare.Gui.Views;

internal sealed class RollInfoPicker : Window
{
    private static readonly IBrush Surface = new SolidColorBrush(Color.Parse("#222623"));
    private static readonly IBrush Line = new SolidColorBrush(Color.Parse("#383C39"));
    private static readonly IBrush Accent = new SolidColorBrush(Color.Parse("#FFC267"));
    private static readonly IBrush Quiet = new SolidColorBrush(Color.Parse("#302F27"));

    internal sealed record Entry(string Name, CanisterCatalog.Stock? Stock = null, string? Address = null, bool Added = false)
    {
        internal static Entry ForStock(CanisterCatalog.Stock stock) => new(stock.DisplayName, stock);

        internal bool Matches(string[] terms)
        {
            var fields = new[] { Name, Address, Stock?.Attrs.Manufacturer, Stock?.Attrs.Iso?.ToString(), Stock?.Notes }
                .Concat(Stock?.Tags ?? []);
            return terms.All(term => fields.Any(field => field?.Contains(term, StringComparison.CurrentCultureIgnoreCase) == true));
        }
    }

    internal static IEnumerable<Entry> Choices(IEnumerable<string?> values) => values
        .OfType<string>().Select(value => value.Trim()).Where(value => value.Length != 0)
        .Distinct(StringComparer.OrdinalIgnoreCase).Select(value => new Entry(value));

    internal RollInfoPicker(string title, string watermark, string addLabel, string fieldLabel,
        IEnumerable<Entry> choices, string current, string? selectedId = null, string? subtitle = null,
        bool searchAddresses = false)
    {
        Title = Loc.T(title);
        Width = 510;
        Height = searchAddresses ? 500 : 560;
        MinWidth = subtitle is null ? 390 : 490;
        MinHeight = 330;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SystemDecorations = SystemDecorations.None;
        RequestedThemeVariant = ThemeVariant.Dark;
        Background = Brushes.Transparent;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];

        var search = new TextBox
        {
            Watermark = Loc.T(watermark), CornerRadius = new CornerRadius(14), MinHeight = 30,
            Padding = new Thickness(8, 4), VerticalContentAlignment = VerticalAlignment.Center,
            InnerLeftContent = new Controls.Icon
            {
                Data = Geometry.Parse("M10.5 10.5L14 14 M7 2.5A4.5 4.5 0 1 0 7 11.5A4.5 4.5 0 1 0 7 2.5"),
                Width = 16, Height = 16, Margin = new Thickness(7, 0, 0, 0), Opacity = .65, IsHitTestVisible = false,
            },
        };
        search.Classes.Add("clearButton");
        AutomationProperties.SetName(search, Loc.T(watermark));
        var add = Action("+");
        add.Width = add.Height = 32;
        add.Padding = default;
        add.CornerRadius = new CornerRadius(16);
        add.VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetName(add, Loc.T(addLabel));
        ToolTip.SetTip(add, Loc.T(addLabel));
        add.Margin = new Thickness(6, 0, 0, 0);
        var searchBar = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Width = subtitle is null ? 250 : 332,
            HorizontalAlignment = HorizontalAlignment.Right };
        searchBar.Children.Add(search);
        Grid.SetColumn(add, 1);
        searchBar.Children.Add(add);

        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Margin = new Thickness(16) };
        var heading = new StackPanel { Spacing = 3, Margin = new Thickness(0, 0, 8, 0), MaxWidth = 120,
            VerticalAlignment = VerticalAlignment.Center };
        if (!searchAddresses)
            heading.Children.Add(new TextBlock { Text = Title, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap });
        if (subtitle is not null)
            heading.Children.Add(new TextBlock { Text = subtitle, Opacity = .7, FontSize = 12, TextWrapping = TextWrapping.Wrap });
        header.Children.Add(heading);
        Grid.SetColumn(searchBar, 1);
        header.Children.Add(searchBar);
        header.Background = Brushes.Transparent;
        header.PointerPressed += (_, e) =>
        {
            if (e.Source == header && e.GetCurrentPoint(header).Properties.IsLeftButtonPressed) BeginMoveDrag(e);
        };

        var list = new ListBox
        {
            Background = Brushes.Transparent, SelectionMode = SelectionMode.Single,
            ItemsPanel = new FuncTemplate<Panel?>(() => new StackPanel()),
        };
        var center = new StackPanel { Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var emptyTitle = new TextBlock { FontWeight = FontWeight.SemiBold, TextAlignment = TextAlignment.Center };
        var emptyHint = new TextBlock { Opacity = .75, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap };
        center.Children.Add(emptyTitle);
        center.Children.Add(emptyHint);
        center.IsHitTestVisible = false;
        var results = new Panel();
        results.Children.Add(list);
        results.Children.Add(center);
        var typed = Action("");
        typed.HorizontalAlignment = HorizontalAlignment.Left;
        var status = new TextBlock { Opacity = .75, FontSize = 12, Margin = new Thickness(0, 6, 0, 3) };
        var body = new DockPanel { Margin = new Thickness(16, 0, 16, 12) };
        DockPanel.SetDock(typed, Dock.Top);
        DockPanel.SetDock(status, Dock.Top);
        body.Children.Add(typed);
        body.Children.Add(status);
        body.Children.Add(results);

        var clear = Action(Loc.T("清除"));
        clear.IsVisible = !string.IsNullOrWhiteSpace(current);
        var cancel = Action(Loc.T("取消"));
        cancel.IsCancel = true;
        var apply = Action(Loc.T("选择"));
        apply.IsDefault = true;
        var footer = new DockPanel { LastChildFill = false, Margin = new Thickness(16, 12) };
        DockPanel.SetDock(clear, Dock.Left);
        footer.Children.Add(clear);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        actions.Children.Add(cancel);
        actions.Children.Add(apply);
        DockPanel.SetDock(actions, Dock.Right);
        footer.Children.Add(actions);
        var layout = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto") };
        layout.Children.Add(header);
        Grid.SetRow(body, 1);
        layout.Children.Add(body);
        var footerBorder = new Border { Child = footer, BorderThickness = new Thickness(0, 1, 0, 0), BorderBrush = Line };
        Grid.SetRow(footerBorder, 2);
        layout.Children.Add(footerBorder);
        Content = new Border { Background = Surface, BorderBrush = Line, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(16), ClipToBounds = true, Child = layout };

        var art = new Dictionary<CanisterCatalog.Stock, Image>();
        var entries = choices.OrderBy(choice => choice.Name, StringComparer.CurrentCultureIgnoreCase).Select(MakeRow).ToArray();
        bool mapAvailable = searchAddresses && OperatingSystem.IsMacOS();
        bool closed = false;
        CancellationTokenSource? request = null;

        clear.Click += (_, _) => Close(new Entry(""));
        cancel.Click += (_, _) => Close(null);
        apply.Click += (_, _) => SelectCurrent();
        typed.Click += (_, _) => UseTypedLocation();
        list.SelectionChanged += (_, _) => apply.IsEnabled = list.SelectedItem is ListBoxItem;
        list.DoubleTapped += (_, e) =>
        {
            if (e.Source is Visual source && source.FindAncestorOfType<ListBoxItem>(includeSelf: true) is not null)
                SelectCurrent();
        };
        search.TextChanged += (_, _) => Refresh();
        add.Click += async (_, _) =>
        {
            string? value = await new PromptDialog(Loc.T(addLabel), Loc.T(fieldLabel), search.Text ?? "").ShowDialog<string?>(this);
            if (!string.IsNullOrWhiteSpace(value)) Close(FindOrAdd(value.Trim()));
        };
        Closed += (_, _) =>
        {
            closed = true;
            request?.Cancel();
            foreach (Image image in art.Values)
            {
                (image.Source as Bitmap)?.Dispose();
                image.Source = null;
            }
        };
        Refresh();
        list.SelectedItem = selectedId is null
            ? entries.FirstOrDefault(row => ((Entry)row.Tag!).Name.Equals(current, StringComparison.OrdinalIgnoreCase))
            : entries.FirstOrDefault(row => ((Entry)row.Tag!).Stock?.Id == selectedId);
        Opened += async (_, _) =>
        {
            search.Focus();
            foreach (var (stock, image) in art)
            {
                if (closed) return;
                try
                {
                    var cutout = await Task.Run(() => CanisterCatalog.LoadCutout(stock, 192));
                    if (closed) return;
                    image.Source = cutout.ToBitmap();
                }
                catch (Exception ex) when (ex is IOException or SixLabors.ImageSharp.ImageFormatException)
                {
                    Console.Error.WriteLine($"[canister] {stock.Id}: {ex.Message}");
                }
            }
        };

        void Refresh()
        {
            request?.Cancel();
            string query = search.Text?.Trim() ?? "";
            typed.IsVisible = searchAddresses && query.Length > 0;
            string[] terms = query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var matches = entries.Where(row => ((Entry)row.Tag!).Matches(terms)).ToArray();
            ShowRows(matches);
            emptyTitle.Text = searchAddresses ? Loc.T(title) : Loc.T("没有匹配的选项");
            emptyHint.Text = Loc.T(searchAddresses ? "搜索地点或地址，也可以直接保存输入内容。" : "点击搜索栏右侧的加号添加选项。");
            if (typed.IsVisible)
                typed.Content = EntryText(Loc.T("使用输入的地点"), query, Accent);
            status.IsVisible = mapAvailable && query.Length > 0;
            if (status.IsVisible)
            {
                status.Text = Loc.T("正在搜索 Apple 地图…");
                request = new CancellationTokenSource();
                _ = LoadAddressesAsync(query, matches, request);
            }
        }

        async Task LoadAddressesAsync(string query, ListBoxItem[] matches, CancellationTokenSource pending)
        {
            try
            {
                await Task.Delay(550, pending.Token);
                var found = await MacOSAddressSearch.SearchAsync(query, pending.Token);
                if (pending.IsCancellationRequested || closed) return;
                status.Text = Loc.T(found is null ? "暂时无法搜索 Apple 地图" : found.Length == 0 ? "Apple 地图没有找到匹配结果" : "Apple 地图结果");
                if (found is { Length: > 0 })
                    ShowRows(matches.Concat(found.Distinct().Select(item => MakeRow(new Entry(item.Name, Address: item.Address)))));
            }
            catch (OperationCanceledException) when (pending.IsCancellationRequested) { }
            catch (Exception ex) when (ex is TimeoutException or System.Text.Json.JsonException)
            {
                if (!pending.IsCancellationRequested && !closed) status.Text = Loc.T("暂时无法搜索 Apple 地图");
            }
            finally
            {
                if (ReferenceEquals(request, pending)) request = null;
                pending.Dispose();
            }
        }

        void ShowRows(IEnumerable<ListBoxItem> rows)
        {
            var selected = list.SelectedItem as ListBoxItem;
            var displayed = rows.ToArray();
            list.ItemsSource = displayed;
            if (selected is not null && displayed.Contains(selected)) list.SelectedItem = selected;
            list.IsVisible = list.ItemCount > 0;
            center.IsVisible = !list.IsVisible && !typed.IsVisible;
            apply.IsEnabled = list.SelectedItem is ListBoxItem;
        }

        void SelectCurrent()
        {
            if (list.SelectedItem is ListBoxItem { Tag: Entry choice }) Close(choice);
        }

        void UseTypedLocation()
        {
            if (search.Text?.Trim() is { Length: > 0 } text) Close(FindOrAdd(text));
        }

        Entry FindOrAdd(string name) => entries.Select(row => (Entry)row.Tag!)
            .FirstOrDefault(choice => choice.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) ?? new Entry(name, Added: true);

        ListBoxItem MakeRow(Entry choice)
        {
            Control content = EntryText(choice.Name, choice.Address, searchAddresses ? Accent : null);
            if (choice.Stock is { } stock)
            {
                var image = new Image { Width = 48, Height = 60, Stretch = Stretch.Uniform };
                art.Add(stock, image);
                string details = string.Join(" · ", (stock.Attrs.Iso is int iso ? new[] { $"ISO {iso}" } : [])
                    .Concat(stock.Tags).Concat(string.IsNullOrWhiteSpace(stock.Notes) ? [] : new[] { stock.Notes }));
                var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("66,*") };
                grid.Children.Add(image);
                var text = EntryText(choice.Name, details);
                Grid.SetColumn(text, 1);
                grid.Children.Add(text);
                content = grid;
            }
            return new ListBoxItem { Content = content, Tag = choice };
        }
    }

    private static StackPanel EntryText(string name, string? detail, IBrush? foreground = null)
    {
        var text = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
        var title = new TextBlock { Text = name, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
        if (foreground is not null) title.Foreground = foreground;
        text.Children.Add(title);
        if (!string.IsNullOrWhiteSpace(detail))
        {
            var subtitle = new TextBlock { Text = detail, Opacity = .75, FontSize = 12, TextWrapping = TextWrapping.Wrap };
            if (foreground is not null) subtitle.Foreground = foreground;
            text.Children.Add(subtitle);
        }
        return text;
    }

    private static Button Action(string label) => new()
    {
        Content = label, Background = Quiet, Foreground = Accent, CornerRadius = new CornerRadius(6),
        Padding = new Thickness(12, 5), HorizontalContentAlignment = HorizontalAlignment.Center,
    };
}
