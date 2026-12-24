using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using YingView.Core;
using YingView.Imaging;

namespace YingView.Review;

/// <summary>A local, manual two-image comparison workspace. It never writes to source images.</summary>
public sealed class ReviewView : UserControl, IDisposable
{
    private readonly string[] _files;
    private readonly PhotoSelectionStore? _selectionStore;
    private readonly string _selectionList;
    private readonly bool _isZh;
    private readonly ComboBox[] _pickers = new ComboBox[2];
    private readonly ImageSurface[] _surfaces = new ImageSurface[2];
    private readonly TextBlock[] _dimensions = new TextBlock[2];
    private readonly string[] _details = ["", ""];
    private readonly TextBlock[] _decisions = new TextBlock[2];
    private readonly Button[][] _decisionButtons = [new Button[2], new Button[2]];
    private readonly int[] _loadGeneration = new int[2];
    private readonly SemaphoreSlim[] _loadGates = [new(1, 1), new(1, 1)];
    private readonly Dictionary<string, string> _marks = new(StringComparer.OrdinalIgnoreCase);
    private readonly Brush[] _canvasBrushes = [new SolidColorBrush(Color.FromRgb(17, 20, 23)), Brushes.White, CheckerBrush()];
    private readonly string[] _backgroundNames;
    private Button? _exportButton;
    private int _backgroundIndex;
    private bool _syncing = true;
    private readonly bool[] _sideReady = new bool[2];
    private readonly bool[] _sideLoading = new bool[2];
    private bool _closed;
    internal event Action? BackRequested;

    public ReviewView(string[] files, string current, bool isZh, PhotoSelectionStore? selectionStore = null, string selectionList = "favorites")
    {
        _isZh = isZh; _selectionStore = selectionStore; _selectionList = selectionList;
        _backgroundNames = isZh ? ["深色", "浅色", "棋盘"] : ["Dark", "Light", "Checker"];
        _files = (files ?? []).Where(ImageLoader.Supports).Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (_files.Length < 2) throw new ArgumentException(isZh ? "至少需要两个受支持的图片文件。" : "At least two supported image files are required.", nameof(files));
        var start = Array.FindIndex(_files, p => string.Equals(p, SafeFullPath(current), StringComparison.OrdinalIgnoreCase));
        if (start < 0) start = 0;
        var second = (start + 1) % _files.Length;

        Focusable = true;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        Background = new SolidColorBrush(Color.FromRgb(17, 20, 23));
        Foreground = Brushes.White;
        FontFamily = new FontFamily("Segoe UI, Microsoft YaHei UI");
        UseLayoutRounding = true;
        Resources["HoverBrush"] = BrushFrom("#303A3E");
        Resources["PressedBrush"] = BrushFrom("#202824");
        SetResourceReference(FrameworkElement.TagProperty, "ControlTextSize");
        Content = BuildContent(start, second);
        ApplyTextScaling(Content);
        RefreshExportButton();
        Loaded += async (_, _) => { if (!_closed && _loadGeneration.All(generation => generation == 0)) await LoadPairAsync(start, second); };
        PreviewKeyDown += (_, e) =>
        {
            var key = e.Key == Key.ImeProcessed ? e.ImeProcessedKey : e.Key;
            if (e.OriginalSource is TextBox || Keyboard.FocusedElement is ComboBox { IsDropDownOpen: true }) return;
            if (key == Key.Escape) { e.Handled = true; BackRequested?.Invoke(); return; }
            if (key is System.Windows.Input.Key.F or System.Windows.Input.Key.D0 or System.Windows.Input.Key.NumPad0)
            { FitBoth(); e.Handled = true; }
        };
    }

    public void Dispose()
    {
        if (_closed) return;
        _closed = true;
        for (var i = 0; i < _loadGeneration.Length; i++)
        {
            _loadGeneration[i]++;
            _sideLoading[i] = false;
            ClearSide(i);
        }
    }

    private const string Pending = "Pending";
    private const string Keep = "Keep";
    private string T(string zh, string en) => _isZh ? zh : en;

    private UIElement BuildContent(int leftIndex, int rightIndex)
    {
        var root = new Grid { Margin = new Thickness(16, 14, 16, 12), Background = Background };
        TextElement.SetForeground(root, Foreground);
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var header = new Grid { Margin = new Thickness(2, 0, 2, 10) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var titleStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        titleStack.Children.Add(new TextBlock { Text = T("对照审阅", "Compare review"), FontSize = 17, FontWeight = FontWeights.SemiBold });
        titleStack.Children.Add(new TextBlock { Text = T("双图同步查看 · 人工标记", "Synchronized view · Manual review"), TextWrapping = TextWrapping.Wrap, FontSize = 11, Foreground = BrushFrom("#A9B1B8"), Margin = new Thickness(0, 2, 0, 0) });
        header.Children.Add(titleStack);
        var headerActions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
        var back = MakeButton(_selectionStore is null ? T("返回看图", "Back to viewer") : T("返回选片", "Back to selection"), subtle: true);
        back.Click += (_, _) => BackRequested?.Invoke();
        headerActions.Children.Add(back);
        var fit = MakeButton(T("适合", "Fit"), subtle: true);
        fit.ToolTip = T("完整显示两张图片 · F", "Fit both images · F");
        fit.Click += (_, _) => FitBoth(); headerActions.Children.Add(fit);
        var syncToggle = MakeButton(T("同步视图：开", "Sync view: On"), subtle: true);
        syncToggle.ToolTip = T("同步两侧缩放和画面位置", "Synchronize zoom and image position");
        syncToggle.Click += (_, _) =>
        {
            _syncing = !_syncing;
            syncToggle.Content = T(_syncing ? "同步视图：开" : "同步视图：关", _syncing ? "Sync view: On" : "Sync view: Off");
            if (_syncing) Synchronize(0);
        };
        var backgroundButton = MakeButton(BackgroundLabel(), subtle: true);
        backgroundButton.MinWidth = 76;
        backgroundButton.ToolTip = T("切换透明图的显示底色", "Cycle the transparency preview background");
        backgroundButton.Click += (_, _) => CycleBackground(backgroundButton);
        headerActions.Children.Add(syncToggle); headerActions.Children.Add(backgroundButton);
        Grid.SetColumn(headerActions, 1); header.Children.Add(headerActions);
        root.Children.Add(header);

        var comparison = new Grid { Margin = new Thickness(0, 0, 0, 12) };
        comparison.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        comparison.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
        comparison.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        AddPane(comparison, 0, leftIndex);
        AddPane(comparison, 2, rightIndex);
        Grid.SetRow(comparison, 1); root.Children.Add(comparison);

        var footer = new Grid { Margin = new Thickness(2, 2, 2, 0) };
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var help = new TextBlock { Text = T("滚轮缩放 · 拖动画面", "Wheel to zoom · Drag to pan"), FontSize = 11, Foreground = BrushFrom("#A9B1B8"), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        footer.Children.Add(help);
        _exportButton = MakeButton(T("导出 CSV…", "Export CSV…"), primary: true);
        _exportButton.Click += async (_, _) => await ExportCsvAsync();
        Grid.SetColumn(_exportButton, 1); footer.Children.Add(_exportButton);
        Grid.SetRow(footer, 2); root.Children.Add(footer);
        return root;
    }

    private void AddPane(Grid parent, int column, int initialIndex)
    {
        var pane = new Grid();
        pane.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        pane.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        pane.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        int side = column == 0 ? 0 : 1;
        var selector = new Grid { Margin = new Thickness(0, 0, 0, 7) };
        selector.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        selector.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var sideLabel = new TextBlock { Text = _isZh ? (side == 0 ? "左图" : "右图") : (side == 0 ? "LEFT" : "RIGHT"), FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = BrushFrom("#A9B1B8"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 10, 0) };
        selector.Children.Add(sideLabel);
        var picker = new ComboBox { MinHeight = 32, Padding = new Thickness(8, 4, 8, 4), Background = BrushFrom("#20262B"), Foreground = BrushFrom("#EDF0F2"), BorderBrush = BrushFrom("#3B454D"), FontSize = 12, MaxDropDownHeight = 360 };
        var itemStyle = new Style(typeof(ComboBoxItem));
        itemStyle.Setters.Add(new Setter(Control.ForegroundProperty, BrushFrom("#20242A")));
        itemStyle.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.White));
        itemStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(8, 5, 8, 5)));
        picker.ItemContainerStyle = itemStyle;
        picker.ItemsSource = BuildDisplayNames(_files);
        picker.SelectedIndex = initialIndex;
        picker.SelectionChanged += async (_, _) =>
        {
            if (picker.SelectedIndex < 0) return;
            var path = _files[picker.SelectedIndex];
            await LoadSideAsync(side, path);
        };
        _pickers[side] = picker;
        Grid.SetColumn(picker, 1); selector.Children.Add(picker);
        pane.Children.Add(selector);

        var surface = new ImageSurface { CanvasBrush = _canvasBrushes[_backgroundIndex], AlphaBackground = "dark" };
        surface.ViewChanged += () => { if (_syncing && !_syncingNow) Synchronize(side); };
        _surfaces[side] = surface;
        ImageContextMenu.Attach(surface, T, () => _sideReady[side] ? new(_files[picker.SelectedIndex], surface.Document) : null, text => ShowNotice(side, text));
        var border = new Border { Background = BrushFrom("#0C0E10"), BorderBrush = BrushFrom("#333A41"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(5), ClipToBounds = true, Child = surface };
        Grid.SetRow(border, 1); pane.Children.Add(border);

        var status = new Grid { Margin = new Thickness(1, 8, 1, 0) };
        status.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        status.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var leftStatus = new StackPanel();
        var decisionText = new TextBlock { Text = T("待定", "Pending"), FontSize = 12, Foreground = BrushFrom("#A9B1B8") };
        var dimensions = new TextBlock { Text = "", FontSize = 11, Foreground = BrushFrom("#8E979E"), Margin = new Thickness(0, 3, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
        leftStatus.Children.Add(decisionText); leftStatus.Children.Add(dimensions);
        status.Children.Add(leftStatus);
        var choices = new StackPanel { Orientation = Orientation.Horizontal };
        var keep = MakeButton(_selectionStore is null ? T("保留", "Keep") : T("收藏", "Favorite"), subtle: true);
        keep.Click += (_, _) => SetMark(side, Keep);
        var pending = MakeButton(_selectionStore is null ? T("待定", "Pending") : T("取消收藏", "Unfavorite"), subtle: true);
        pending.Click += (_, _) => SetMark(side, Pending);
        _decisionButtons[side][0] = keep; _decisionButtons[side][1] = pending;
        choices.Children.Add(keep); choices.Children.Add(pending);
        Grid.SetColumn(choices, 1); status.Children.Add(choices);
        Grid.SetRow(status, 2); pane.Children.Add(status);
        _dimensions[side] = dimensions; _decisions[side] = decisionText;
        Grid.SetColumn(pane, column); parent.Children.Add(pane);
    }

    private bool _syncingNow;
    private void Synchronize(int sourceSide)
    {
        if (_closed || !_syncing || _syncingNow || _surfaces.Any(s => s?.Document is null)) return;
        var srcSurface = _surfaces[sourceSide];
        var src = srcSurface.View;
        var dstSurface = _surfaces[1 - sourceSide];
        var dst = dstSurface.View;
        if (src.ViewportWidth <= 0 || src.ViewportHeight <= 0 || dst.ViewportWidth <= 0 || dst.ViewportHeight <= 0) return;
        _syncingNow = true;
        try
        {
            dstSurface.Fit(ViewportFitMode.Contain);
            var srcBase = FitScale(srcSurface);
            var dstBase = FitScale(dstSurface);
            var relativeZoom = src.Scale / srcBase;
            if (Math.Abs(relativeZoom - 1) < 0.000001) return;
            var targetScale = dstBase * relativeZoom;
            dst.ZoomAt(targetScale / dst.Scale, dst.ViewportWidth / 2, dst.ViewportHeight / 2);
            var targetX = MapPan(src.OffsetX, src.DisplayWidth, src.ViewportWidth, dst.DisplayWidth, dst.ViewportWidth);
            var targetY = MapPan(src.OffsetY, src.DisplayHeight, src.ViewportHeight, dst.DisplayHeight, dst.ViewportHeight);
            dst.Pan(targetX - dst.OffsetX, targetY - dst.OffsetY);
        }
        finally { _syncingNow = false; }
    }

    private void FitBoth()
    {
        _syncingNow = true;
        try { foreach (var surface in _surfaces) surface.Fit(ViewportFitMode.Contain); }
        finally { _syncingNow = false; }
    }

    private static double FitScale(ImageSurface surface)
    {
        var doc = surface.Document!;
        return Math.Min(surface.View.ViewportWidth / doc.Width, surface.View.ViewportHeight / doc.Height);
    }

    private static double MapPan(double sourceOffset, double sourceDisplay, double sourceViewport, double targetDisplay, double targetViewport)
    {
        var sourceTravel = sourceViewport - sourceDisplay;
        var targetTravel = targetViewport - targetDisplay;
        if (sourceTravel >= -0.5 || targetTravel >= -0.5) return (targetViewport - targetDisplay) / 2;
        var position = Math.Clamp(sourceOffset / sourceTravel, 0, 1);
        return position * targetTravel;
    }

    private async Task LoadPairAsync(int left, int right)
    {
        await LoadSideAsync(0, _files[left]);
        await LoadSideAsync(1, _files[right]);
    }

    private async Task LoadSideAsync(int side, string path)
    {
        if (_closed) return;
        var generation = ++_loadGeneration[side];
        _sideReady[side] = false;
        _sideLoading[side] = true;
        foreach (var button in _decisionButtons[side]) button.IsEnabled = false;
        ClearSide(side);
        _dimensions[side].Text = T("正在读取图片…", "Loading image…");
        _decisions[side].Text = T("读取中", "Loading");
        _decisions[side].Foreground = BrushFrom("#A9B1B8");
        RefreshExportButton();

        try
        {
            await _loadGates[side].WaitAsync();
            try
            {
                if (!IsCurrentLoad(side, path, generation)) return;
                var doc = await Task.Run(() => ImageLoader.Load(path));
                if (!IsCurrentLoad(side, path, generation)) { doc.Dispose(); return; }
                _surfaces[side].SetDocument(doc, ViewportFitMode.Contain);
                _dimensions[side].Text = $"{doc.Width:N0} × {doc.Height:N0} px · {doc.Format}";
                var initialMark = Pending;
                try { if (_selectionStore?.Read(_selectionList).Contains(path) == true) initialMark = Keep; }
                catch { _dimensions[side].Text += T(" · 收藏清单暂不可用", " · Favorites unavailable"); }
                _details[side] = _dimensions[side].Text;
                _marks.TryAdd(path, initialMark);
                _sideReady[side] = true;
                _sideLoading[side] = false;
                foreach (var button in _decisionButtons[side]) button.IsEnabled = true;
                RefreshDecision(side);
                if (_syncing) Synchronize(side);
                RefreshExportButton();
            }
            finally { _loadGates[side].Release(); }
        }
        catch
        {
            if (!IsCurrentLoad(side, path, generation)) return;
            ClearSide(side);
            _sideReady[side] = false;
            _sideLoading[side] = false;
            foreach (var button in _decisionButtons[side]) button.IsEnabled = false;
            _dimensions[side].Text = T("无法读取此图片，请选择其他文件。", "Could not read this image. Choose another file.");
            _decisions[side].Text = T("不可用", "Unavailable");
            RefreshExportButton();
        }
    }

    private async void ShowNotice(int side, string text)
    {
        _dimensions[side].Text = text;
        await Task.Delay(TimeSpan.FromSeconds(3));
        if (_dimensions[side].Text == text) _dimensions[side].Text = _details[side];
    }

    private void ClearSide(int side)
    {
        var previous = _surfaces[side].Document;
        _surfaces[side].SetDocument(null, ViewportFitMode.Contain);
        previous?.Dispose();
    }

    private bool IsCurrentLoad(int side, string path, int generation) =>
        !_closed && generation == _loadGeneration[side] && _pickers[side].SelectedIndex >= 0 &&
        string.Equals(_files[_pickers[side].SelectedIndex], path, StringComparison.OrdinalIgnoreCase);

    private void SetMark(int side, string mark)
    {
        if (!_sideReady[side] || _pickers[side].SelectedIndex < 0) return;
        var path = _files[_pickers[side].SelectedIndex];
        try { _selectionStore?.Set(_selectionList, [path], mark == Keep); }
        catch (Exception e) { MessageBox.Show(Window.GetWindow(this), e.Message, T("收藏未保存", "Favorite not saved")); return; }
        _marks[path] = mark;
        RefreshDecision(0); RefreshDecision(1);
    }

    private void RefreshDecision(int side)
    {
        if (!_sideReady[side]) return;
        int index = _pickers[side].SelectedIndex;
        if (index < 0) return;
        var mark = _marks.GetValueOrDefault(_files[index], Pending);
        _decisions[side].Text = _selectionStore is null
            ? (mark == Keep ? T("已标记保留", "Marked to keep") : T("待定", "Pending"))
            : (mark == Keep ? T("已收藏", "Favorite") : T("未收藏", "Not favorited"));
        _decisions[side].Foreground = mark == Keep ? BrushFrom("#91D9C5") : BrushFrom("#A9B1B8");
    }

    private void RefreshExportButton()
    {
        if (_exportButton is not null)
            _exportButton.IsEnabled = !_closed && _marks.Count > 0 && !_sideLoading.Any(loading => loading);
    }

    private void ApplyTextScaling(object? node)
    {
        if (node is not DependencyObject element) return;
        if (element is Control control && control is not Window)
        {
            var ratio = Math.Max(0.7, control.FontSize / 13d);
            control.SetBinding(Control.FontSizeProperty, TextScaleBinding(ratio));
        }
        else if (element is TextBlock text)
        {
            var ratio = Math.Max(0.7, text.FontSize / 13d);
            text.SetBinding(TextBlock.FontSizeProperty, TextScaleBinding(ratio));
        }

        foreach (var child in LogicalTreeHelper.GetChildren(element).OfType<DependencyObject>().ToArray())
            ApplyTextScaling(child);
    }

    private Binding TextScaleBinding(double ratio) => new("Tag")
    {
        Source = this,
        Converter = TextScaleConverter.Instance,
        ConverterParameter = ratio,
        FallbackValue = 13 * ratio,
        TargetNullValue = 13 * ratio
    };

    private sealed class TextScaleConverter : IValueConverter
    {
        public static TextScaleConverter Instance { get; } = new();
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            var ratio = parameter is double factor ? factor : 1d;
            return value is double baseSize && double.IsFinite(baseSize) && baseSize > 0 ? baseSize * ratio : 13 * ratio;
        }
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
    }

    private void CycleBackground(Button button)
    {
        _backgroundIndex = (_backgroundIndex + 1) % _canvasBrushes.Length;
        foreach (var surface in _surfaces)
        {
            if (surface is null) continue;
            surface.CanvasBrush = _canvasBrushes[_backgroundIndex];
            surface.AlphaBackground = _backgroundIndex switch { 1 => "light", 2 => "checker", _ => "dark" };
            surface.InvalidateVisual();
        }
        button.Content = BackgroundLabel();
    }

    private string BackgroundLabel() => T($"底色 · {_backgroundNames[_backgroundIndex]}", $"BG · {_backgroundNames[_backgroundIndex]}");

    private async Task ExportCsvAsync()
    {
        var dialog = new SaveFileDialog { Title = T("导出本次审阅清单", "Export this review list"), Filter = "CSV (*.csv)|*.csv", DefaultExt = ".csv", AddExtension = true, FileName = $"YingView-review-{DateTime.Now:yyyyMMdd-HHmm}.csv" };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        var rows = _marks.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase).ToArray();
        var sb = new StringBuilder();
        sb.AppendLine(T("文件,标记", "File,Decision"));
        foreach (var (path, mark) in rows)
            sb.Append(Csv(_selectionStore is null ? path : Path.GetFileName(path))).Append(',').AppendLine(Csv(_selectionStore is null ? (mark == Keep ? T("保留", "Keep") : T("待定", "Pending")) : (mark == Keep ? T("已收藏", "Favorite") : T("未收藏", "Not favorited"))));
        try
        {
            await File.WriteAllTextAsync(dialog.FileName, sb.ToString(), new UTF8Encoding(true));
            MessageBox.Show(Window.GetWindow(this), T("清单已导出。原图片未作修改。", "The list was exported. Original images were not changed."), T("导出完成", "Export complete"), MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(Window.GetWindow(this), T("导出失败：", "Export failed: ") + ex.Message, T("无法导出", "Could not export"), MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private static string Csv(string value)
    {
        var safe = value;
        var first = safe.TrimStart();
        if (first.Length > 0 && "=+-@\t\r\n".Contains(first[0])) safe = "'" + safe;
        return "\"" + safe.Replace("\"", "\"\"") + "\"";
    }

    private Button MakeButton(string text, bool primary = false, bool subtle = false)
    {
        var button = new Button { Content = text, Padding = new Thickness(11, 6, 11, 6), Margin = new Thickness(3, 0, 0, 0), FontSize = 12, FontWeight = FontWeights.Medium, Cursor = System.Windows.Input.Cursors.Hand, BorderThickness = new Thickness(1), BorderBrush = BrushFrom(primary ? "#557C72" : "#343D43"), Background = BrushFrom(primary ? "#263A35" : subtle ? "#20262B" : "#262C30"), Foreground = BrushFrom("#EDF0F2") };
        button.MouseEnter += (_, _) => button.Background = (Brush)FindResource("HoverBrush");
        button.MouseLeave += (_, _) => button.Background = BrushFrom(primary ? "#263A35" : subtle ? "#20262B" : "#262C30");
        button.PreviewMouseDown += (_, _) => button.Background = (Brush)FindResource("PressedBrush");
        button.PreviewMouseUp += (_, _) => button.Background = button.IsMouseOver ? (Brush)FindResource("HoverBrush") : BrushFrom(primary ? "#263A35" : subtle ? "#20262B" : "#262C30");
        return button;
    }

    private static Brush BrushFrom(string color) => new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
    private static string[] BuildDisplayNames(string[] files)
    {
        var result = new string[files.Length];
        var groups = files.Select((path, index) => (Path: path, Index: index, Name: Path.GetFileName(path) ?? path))
            .GroupBy(item => item.Name, StringComparer.OrdinalIgnoreCase);
        foreach (var group in groups)
        {
            var entries = group.ToArray();
            if (entries.Length == 1) { result[entries[0].Index] = entries[0].Name; continue; }
            var parentParts = entries.Select(entry => (entry.Index, Parts: (Path.GetDirectoryName(entry.Path) ?? "").Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries))).ToArray();
            var depth = 1;
            for (; depth <= parentParts.Max(item => item.Parts.Length); depth++)
            {
                var suffixes = parentParts.Select(item => string.Join(Path.DirectorySeparatorChar.ToString(), item.Parts.TakeLast(depth))).ToArray();
                if (suffixes.Distinct(StringComparer.OrdinalIgnoreCase).Count() == entries.Length) break;
            }
            foreach (var item in parentParts)
            {
                var suffix = string.Join(Path.DirectorySeparatorChar.ToString(), item.Parts.TakeLast(Math.Min(depth, item.Parts.Length)));
                result[item.Index] = $"{Path.GetFileName(files[item.Index]) ?? files[item.Index]}  ·  {suffix}";
            }
        }
        return result;
    }
    private static string SafeFullPath(string? path) { try { return string.IsNullOrWhiteSpace(path) ? "" : Path.GetFullPath(path); } catch { return ""; } }

    private static Brush CheckerBrush()
    {
        var drawing = new DrawingGroup();
        using (var dc = drawing.Open())
        {
            var light = new SolidColorBrush(Color.FromRgb(214, 217, 220));
            var dark = new SolidColorBrush(Color.FromRgb(174, 178, 182));
            dc.DrawRectangle(light, null, new Rect(0, 0, 24, 24));
            dc.DrawRectangle(dark, null, new Rect(0, 0, 12, 12));
            dc.DrawRectangle(dark, null, new Rect(12, 12, 12, 12));
        }
        var brush = new DrawingBrush(drawing) { TileMode = TileMode.Tile, ViewportUnits = BrushMappingMode.Absolute, Viewport = new Rect(0, 0, 24, 24), Stretch = Stretch.None };
        brush.Freeze();
        return brush;
    }
}
