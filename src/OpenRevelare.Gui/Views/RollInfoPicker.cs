using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using OpenRevelare.Gui.Services;
using OpenRevelare.Presentation.MacOS;

namespace OpenRevelare.Gui.Views;

internal sealed partial class RollInfoPicker : Window
{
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
        InitializeComponent();
        Title = PickerTitle.Text = Loc.T(title);
        Height = searchAddresses ? 500 : 560;
        PickerSubtitle.Text = subtitle;
        PickerSubtitleBadge.IsVisible = subtitle is not null;
        SearchField.Watermark = Loc.T(watermark);
        AutomationProperties.SetName(SearchField, SearchField.Watermark);
        AutomationProperties.SetName(AddChoice, Loc.T(addLabel));
        ToolTip.SetTip(AddChoice, Loc.T(addLabel));
        PickerHeader.PointerPressed += (_, e) =>
        {
            if (e.Source == PickerHeader && e.GetCurrentPoint(PickerHeader).Properties.IsLeftButtonPressed)
                BeginMoveDrag(e);
        };
        ClearChoice.IsVisible = !string.IsNullOrWhiteSpace(current);

        var art = new Dictionary<CanisterCatalog.Stock, Image>();
        var entries = choices.OrderBy(choice => choice.Name, StringComparer.CurrentCultureIgnoreCase).Select(MakeRow).ToArray();
        bool mapAvailable = searchAddresses && OperatingSystem.IsMacOS();
        bool closed = false;
        CancellationTokenSource? request = null;

        ClearChoice.Click += (_, _) => Close(new Entry(""));
        CancelPicker.Click += (_, _) => Close(null);
        ApplyChoice.Click += (_, _) => SelectCurrent();
        TypedLocation.Click += (_, _) => UseTypedLocation();
        ChoicesList.SelectionChanged += (_, _) => ApplyChoice.IsEnabled = ChoicesList.SelectedItem is ListBoxItem;
        ChoicesList.DoubleTapped += (_, e) =>
        {
            if (e.Source is Visual source && source.FindAncestorOfType<ListBoxItem>(includeSelf: true) is not null)
                SelectCurrent();
        };
        ChoicesList.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter || ChoicesList.SelectedItem is null) return;
            SelectCurrent();
            e.Handled = true;
        };
        SearchField.TextChanged += (_, _) => Refresh();
        SearchField.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Down || ChoicesList.Items.Count == 0) return;
            if (ChoicesList.SelectedIndex < 0) ChoicesList.SelectedIndex = 0;
            ChoicesList.ScrollIntoView(ChoicesList.SelectedItem!);
            ((ListBoxItem)ChoicesList.SelectedItem!).Focus(NavigationMethod.Directional);
            e.Handled = true;
        };
        AddChoice.Click += async (_, _) =>
        {
            string? value = await new PromptDialog(Loc.T(addLabel), Loc.T(fieldLabel), SearchField.Text ?? "").ShowDialog<string?>(this);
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
        ChoicesList.SelectedItem = selectedId is null
            ? entries.FirstOrDefault(row => ((Entry)row.Tag!).Name.Equals(current, StringComparison.OrdinalIgnoreCase))
            : entries.FirstOrDefault(row => ((Entry)row.Tag!).Stock?.Id == selectedId);
        Opened += async (_, _) =>
        {
            SearchField.Focus();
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
            string query = SearchField.Text?.Trim() ?? "";
            TypedLocation.IsVisible = searchAddresses && query.Length > 0;
            string[] terms = query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var matches = entries.Where(row => ((Entry)row.Tag!).Matches(terms)).ToArray();
            ShowRows(matches);
            EmptyTitle.Text = searchAddresses ? Loc.T(title) : Loc.T("没有匹配的选项");
            EmptyHint.Text = Loc.T(searchAddresses ? "搜索地点或地址，也可以直接保存输入内容。" : "点击搜索栏右侧的加号添加选项。");
            if (TypedLocation.IsVisible)
                TypedLocation.Content = EntryText(Loc.T("使用输入的地点"), query);
            SearchStatus.IsVisible = mapAvailable && query.Length > 0;
            if (SearchStatus.IsVisible)
            {
                SearchStatus.Text = Loc.T("正在搜索 Apple 地图…");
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
                SearchStatus.Text = Loc.T(found is null ? "暂时无法搜索 Apple 地图" : found.Length == 0 ? "Apple 地图没有找到匹配结果" : "Apple 地图结果");
                if (found is { Length: > 0 })
                    ShowRows(matches.Concat(found.Distinct().Select(item => MakeRow(new Entry(item.Name, Address: item.Address)))));
            }
            catch (OperationCanceledException) when (pending.IsCancellationRequested) { }
            catch (Exception ex) when (ex is TimeoutException or System.Text.Json.JsonException)
            {
                if (!pending.IsCancellationRequested && !closed) SearchStatus.Text = Loc.T("暂时无法搜索 Apple 地图");
            }
            finally
            {
                if (ReferenceEquals(request, pending)) request = null;
                pending.Dispose();
            }
        }

        void ShowRows(IEnumerable<ListBoxItem> rows)
        {
            var selected = ChoicesList.SelectedItem as ListBoxItem;
            var displayed = rows.ToArray();
            ChoicesList.ItemsSource = displayed;
            if (selected is not null && displayed.Contains(selected)) ChoicesList.SelectedItem = selected;
            ChoicesList.IsVisible = ChoicesList.ItemCount > 0;
            EmptyResults.IsVisible = !ChoicesList.IsVisible && !TypedLocation.IsVisible;
            ApplyChoice.IsEnabled = ChoicesList.SelectedItem is ListBoxItem;
        }

        void SelectCurrent()
        {
            if (ChoicesList.SelectedItem is ListBoxItem { Tag: Entry choice }) Close(choice);
        }

        void UseTypedLocation()
        {
            if (SearchField.Text?.Trim() is { Length: > 0 } text) Close(FindOrAdd(text));
        }

        Entry FindOrAdd(string name) => entries.Select(row => (Entry)row.Tag!)
            .FirstOrDefault(choice => choice.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) ?? new Entry(name, Added: true);

        ListBoxItem MakeRow(Entry choice)
        {
            Control content = EntryText(choice.Name, choice.Address);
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
            var row = new ListBoxItem { Content = content, Tag = choice };
            AutomationProperties.SetName(row, choice.Name);
            return row;
        }
    }

    private static StackPanel EntryText(string name, string? detail)
    {
        var text = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = name, FontWeight = FontWeight.Medium, TextWrapping = TextWrapping.Wrap });
        if (!string.IsNullOrWhiteSpace(detail))
        {
            var subtitle = new TextBlock { Text = detail, TextWrapping = TextWrapping.Wrap };
            subtitle.Classes.Add("muted");
            text.Children.Add(subtitle);
        }
        return text;
    }
}
