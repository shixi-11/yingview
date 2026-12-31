using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using YingView;
using YingView.Core;
using YingView.Files;
using YingView.Review;

namespace YingView.AppTests;

/// <summary>Browsing follows the order File Explorer shows.</summary>
internal static class ExplorerOrderAssertions
{
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }

    internal static async Task Run(string output)
    {
        string[] byName = ["1", "2", "3", "4"];
        Check(ExplorerOrder.Merge(byName, ["4", "other", "2"]).SequenceEqual(["4", "2", "1", "3"]), "Shown images come first and images hidden by a filter follow in name order.");
        Check(ExplorerOrder.Merge(byName, []).SequenceEqual(byName), "Without an Explorer view the name order remains.");

        var folder = Fixtures(Path.Combine(output, "explorer-order"));
        var expected = Directory.GetFiles(folder, "*.*g").Concat(Directory.GetFiles(folder, "*.bmp")).OrderBy(Path.GetFileName, NaturalStringComparer.Explorer).ToArray();
        var viewer = Viewer(output);
        await Call(viewer, "OpenPaths", (object)new[] { folder });
        Check(Files(viewer).SequenceEqual(expected) && Path.GetFileName(expected[0]) == "a (1).png", "A folder that is not open in Explorer uses Explorer's name order.");
        await Call(viewer, "OpenPaths", (object)expected.Reverse().Take(4).ToArray());
        Check(Files(viewer).SequenceEqual(expected.TakeLast(4)), "Several opened images use the same order.");
        viewer.Close();
        var selection = new PhotoSelectionView([], "", false, new PhotoSelectionStore(Path.Combine(output, "settings", "explorer-order-favorites.json")));
        await selection.ImportPathsAsync([folder]);
        Check(selection.CurrentFiles.SequenceEqual(expected), "Photo selection uses the same order.");
        selection.Dispose();
    }

    /// <summary>Opt-in check against real Explorer windows. It opens its own hidden windows and leaves every other window alone.</summary>
    internal static async Task RunLive(string output)
    {
        var folder = Fixtures(Path.Combine(output, "explorer-order-live"));
        var other = Fixtures(Path.Combine(output, "explorer-order-other"));
        var images = Directory.GetFiles(folder).Where(p => !p.EndsWith(".txt")).ToArray();
        string[] By<T>(Func<FileInfo, T> key, bool descending = false) =>
            (descending ? images.OrderByDescending(p => key(new(p))) : images.OrderBy(p => key(new(p)))).ToArray();
        var byName = images.OrderBy(Path.GetFileName, NaturalStringComparer.Explorer).ToArray();
        var opened = byName[5];
        var viewer = Viewer(output);
        async Task Expect(string name, IEnumerable<string> expected, string? open = null)
        {
            var clock = Stopwatch.StartNew();
            await Call(viewer, "OpenPaths", (object)new[] { open ?? opened });
            var actual = Files(viewer);
            Console.WriteLine($"{name} ({clock.ElapsedMilliseconds} ms): {string.Join(" | ", actual.Select(Path.GetFileName))}");
            Check(actual.SequenceEqual(expected, StringComparer.OrdinalIgnoreCase), name + ": expected " + string.Join(" | ", expected.Select(Path.GetFileName)));
            Check(((string?)Field(viewer, "_current"))!.Equals(open ?? opened, StringComparison.OrdinalIgnoreCase), name + ": the opened image stays current.");
        }

        await Expect("folder not open", byName);
        using (var window = new ExplorerWindow(folder))
        {
            window.Sort(Name, 1); await Expect("name ascending", byName);
            window.Sort(Name, -1); await Expect("name descending", byName.Reverse());
            window.Sort(Modified, 1); await Expect("modified ascending", By(f => f.LastWriteTimeUtc));
            window.Sort(Modified, -1); await Expect("modified descending", By(f => f.LastWriteTimeUtc, true));

            var shown = Files(viewer); var position = Array.IndexOf(shown, opened);
            foreach (var step in new[] { 1, 1, -1 })
            {
                await Call(viewer, "Navigate", step); position += step;
                Check((string?)Field(viewer, "_current") == shown[(position + shown.Length) % shown.Length], "Next and previous follow the shown order.");
            }
            await Call(viewer, "BuildThumbnails");
            var strip = ((StackPanel)Field(viewer, "Thumbnails")!).Children.OfType<Button>().Select(b => (string)b.ToolTip).ToArray();
            Check(strip.Length > 1 && string.Join('|', shown.Select(Path.GetFileName)).Contains(string.Join('|', strip)), "Thumbnails follow the shown order.");
            window.Sort(Size, -1);
            await Call(viewer, "ReloadCurrent");
            Check(Files(viewer).SequenceEqual(By(f => f.Length, true)), "Refresh reads the current Explorer order.");
            var selection = new PhotoSelectionView([], "", false, new PhotoSelectionStore(Path.Combine(output, "settings", "explorer-order-favorites.json")));
            await selection.ImportPathsAsync([folder]);
            Check(selection.CurrentFiles.SequenceEqual(By(f => f.Length, true)), "Photo selection reads the shown order.");
            selection.Dispose();
            await Call(viewer, "OpenPaths", (object)new[] { folder });
            Check((string?)Field(viewer, "_current") == By(f => f.Length, true)[0], "Opening the folder starts with the first shown image.");
            await Expect("size descending", By(f => f.Length, true));

            window.Sort(Name, 1);
            foreach (var ascending in new[] { true, false })
            {
                window.Group(Extension, ascending);
                await Expect("grouped by extension " + (ascending ? "ascending" : "descending"), window.Shown().Where(images.Contains));
                var groups = Files(viewer).GroupBy(p => Path.GetExtension(p).ToLowerInvariant()).ToArray();
                Check(groups.Length == 3 && groups.SelectMany(g => g).SequenceEqual(Files(viewer)) && groups.All(g => g.SequenceEqual(byName.Where(g.Contains))), "Each group stays together in name order.");
            }
            window.Group(default, true);

            var filtered = byName.Where(p => Path.GetFileName(p).StartsWith("a", StringComparison.OrdinalIgnoreCase)).ToArray();
            var newest = By(f => f.LastWriteTimeUtc, true);
            window.Filter("System.FileName:~<a", filtered.Length); window.Sort(Modified, -1);
            var first = newest.First(filtered.Contains);
            await Expect("filtered, nothing selected", byName, first);
            window.SelectAt(0);
            Check(window.Selected == first, "The test selects the newest filtered image, not " + window.Selected);
            var expected = newest.Where(filtered.Contains).Concat(byName.Except(filtered)).ToArray();
            await Expect("opened from filtered results", expected, first);
            await Call(viewer, "Navigate", 1);
            await Call(viewer, "ReloadCurrent");
            Check(Files(viewer).SequenceEqual(expected) && (string?)Field(viewer, "_current") == expected[1], "Refresh after browsing keeps the filtered order and the current image.");
            window.Navigate(folder, 1200);

            window.Sort(Name, -1);
            // Asking for a folder that is already open would activate its window, so the second one navigates there.
            using var second = new ExplorerWindow(other);
            second.Navigate(folder, 1000);
            second.Sort(Modified, 1);
            window.Select(opened); second.Select(byName[0]);
            await Expect("two windows, opened from the first", byName.Reverse());
            await Expect("two windows, opened from the second", By(f => f.LastWriteTimeUtc), byName[0]);

            second.AddTab(other);
            window.Navigate(other, 1000);
            await Expect("folder in a background tab", By(f => f.LastWriteTimeUtc));
            second.Navigate(folder, 1000);
            second.Sort(Size, 1); second.Select(byName[0]);
            await Expect("same folder in two tabs, active tab first", By(f => f.Length), byName[0]);
            second.CloseTab();
        }
        viewer.Close();

        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        var icons = Directory.GetFiles(desktop);
        var arranged = ExplorerOrder.Arrange(icons);
        Console.WriteLine($"desktop: {icons.Length} files, same set {arranged.ToHashSet().SetEquals(icons)}, same as name order {arranged.SequenceEqual(icons.OrderBy(Path.GetFileName, NaturalStringComparer.Explorer))}");

        var many = Path.Combine(output, "explorer-order-many"); Directory.CreateDirectory(many);
        for (var i = 0; i < 5000; i++) if (Path.Combine(many, $"图{i}.png") is var path && !File.Exists(path)) File.WriteAllBytes(path, []);
        using (var window = new ExplorerWindow(many, 3000))
        {
            window.Sort(Name, -1, 2500);
            var paths = Directory.GetFiles(many); var clock = Stopwatch.StartNew(); var order = ExplorerOrder.Arrange(paths);
            Console.WriteLine($"5000 files: {clock.ElapsedMilliseconds} ms");
            Check(Path.GetFileName(order[0]) == "图4999.png", "A large folder keeps the shown order.");
        }
        Console.WriteLine("Explorer order live assertions passed.");
    }

    private static string Fixtures(string folder)
    {
        string[] names = ["湖碧递手.png", "湖碧回眸.png", "桃杏翻袖.png", "桃杏帘下.jpg", "a.png", "A2.png", "a 2.png", "a10.PNG", "B1.jpg", "b2.png", "a (1).png", "a-1.png",
            "图2.png", "图10.png", "图1.bmp", "说明.txt", "a02.png", "n999999999999999999999999999999.png", "n1000000000000000000000000000000.png"];
        Directory.CreateDirectory(folder);
        for (var i = 0; i < names.Length; i++)
        {
            var path = Path.Combine(folder, names[i]);
            BitmapEncoder encoder = Path.GetExtension(path) switch { ".jpg" => new JpegBitmapEncoder(), ".bmp" => new BmpBitmapEncoder(), _ => new PngBitmapEncoder() };
            encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(4, 3, 96, 96, PixelFormats.Bgr24, null, new byte[36], 12)));
            using (var stream = File.Create(path)) { encoder.Save(stream); stream.SetLength(4096 * (1 + i * 7 % names.Length)); }
            File.SetLastWriteTimeUtc(path, new DateTime(2026, 5, 1).AddDays(i * 11 % names.Length));
        }
        return folder;
    }

    private static MainWindow Viewer(string output) => new(new Preferences(Path.Combine(output, "settings", "explorer-order.json")) { Language = "en", Filmstrip = true });
    private static object? Field(object target, string name) => target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(target);
    private static string[] Files(MainWindow viewer) => (string[])Field(viewer, "_files")!;
    private static Task Call(MainWindow viewer, string method, params object[] args) =>
        (Task)typeof(MainWindow).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(viewer, args)!;

    private static readonly Guid Storage = new("B725F130-47EF-101A-A5F1-02608C9EEBAC");
    private static readonly PropertyKey Name = new(Storage, 10), Size = new(Storage, 12), Modified = new(Storage, 14), Extension = new(new("E4F10A3C-49E6-405D-8288-A23BD4EEAA6C"), 100);

    /// <summary>An Explorer window of this test: opened minimized without activation, then hidden.</summary>
    private sealed class ExplorerWindow : IDisposable
    {
        private static readonly dynamic Windows = Activator.CreateInstance(Type.GetTypeFromCLSID(new("9BA05972-F6A8-11CF-A442-00A0C90A8F39"))!)!;
        private readonly long _handle;
        private dynamic _window;

        public ExplorerWindow(string folder, int settle = 800)
        {
            var before = All().Select(w => (long)w.HWND).ToHashSet();
            ShellExecuteW(0, "open", folder, null, null, 7 /* SW_SHOWMINNOACTIVE */);
            _window = Wait(w => string.Equals(PathOf(w), folder, StringComparison.OrdinalIgnoreCase) && !before.Contains((long)w.HWND));
            _handle = (long)_window.HWND;
            ShowWindow((nint)_handle, 0);
            Thread.Sleep(settle);
        }

        public void Sort(PropertyKey key, int direction, int settle = 400) { View.SetSortColumns([new() { Key = key, Direction = direction }], 1); Thread.Sleep(settle); }
        public void Group(PropertyKey key, bool ascending) { View.SetGroupBy(ref key, ascending); Thread.Sleep(500); }
        public string? Selected => _window.Document.SelectedItems().Count > 0 ? (string)_window.Document.SelectedItems().Item(0).Path : null;
        public void Filter(string text, int results)
        {
            _window.Document.FilterView(text);
            for (var i = 0; i < 200 && Count() != results; i++) Thread.Sleep(50);
            Check(Count() == results, $"The filter shows {Count()} of {results} images at {_window.LocationURL} {_window.LocationName}.");
            Thread.Sleep(400);
            int Count() { View.ItemCount(2, out var count); return count; }
        }
        public void Select(string path) { _window.Document.SelectItem(_window.Document.Folder.ParseName(Path.GetFileName(path)), 1 | 4 /* select, deselect others */); Thread.Sleep(200); }
        public void SelectAt(int index) { View.SelectItem(index, 1 | 4); Thread.Sleep(200); }
        public void Navigate(string location, int settle) { _window.Navigate2(location); Thread.Sleep(settle); }

        public void AddTab(string folder)
        {
            var tab = FindWindowExW((nint)_handle, 0, "ShellTabWindowClass", null);
            var known = Count();
            SendMessageW(tab, 0x111 /* WM_COMMAND */, 0xA21B /* new tab */, 0);
            for (var i = 0; i < 60 && Count() == known; i++) Thread.Sleep(50);
            Check(Count() == known + 1, "The test window opens a second tab.");
            var added = All().Last(w => (long)w.HWND == _handle && PathOf(w) is null);
            _window = added;
            Navigate(folder, 1200);
            int Count() => All().Count(w => (long)w.HWND == _handle);
        }

        /// <summary>Closes the active tab. A window that still has two tabs does not go away when they quit one by one.</summary>
        public void CloseTab()
        {
            SendMessageW(FindWindowExW((nint)_handle, 0, "ShellTabWindowClass", null), 0x111 /* WM_COMMAND */, 0xA021 /* close tab */, 1);
            Thread.Sleep(800);
        }

        /// <summary>Paths in view order.</summary>
        public IEnumerable<string> Shown()
        {
            var view = View;
            view.ItemCount(2, out var count);
            for (var i = 0; i < count; i++)
            {
                view.Item(i, out var item);
                SHGetNameFromIDList(item, 0x80058000, out var path); Marshal.FreeCoTaskMem(item);
                yield return Path.Combine(PathOf(_window) ?? Path.GetDirectoryName(path)!, Path.GetFileName(path));
            }
        }

        public void Dispose()
        {
            foreach (var tab in All().Where(w => (long)w.HWND == _handle).ToArray()) tab.Quit();
            Thread.Sleep(800);
            Check(!All().Any(w => (long)w.HWND == _handle), "The test closes its own Explorer window.");
        }

        private IFolderView2 View
        {
            get
            {
                Guid service = new("4C96BE40-915C-11CF-99D3-00AA004AE837"), id = typeof(IShellBrowser).GUID;
                ((IServiceProvider)(object)_window).QueryService(ref service, ref id, out var browser);
                ((IShellBrowser)browser).QueryActiveShellView(out var view);
                return (IFolderView2)view;
            }
        }
        private static IEnumerable<dynamic> All() { for (var i = 0; i < Windows.Count; i++) if (Windows.Item(i) is { } window) yield return window; }
        private static string? PathOf(dynamic window) { try { return (string)window.Document.Folder.Self.Path is { } path && Path.IsPathFullyQualified(path) ? path : null; } catch { return null; } }
        private static dynamic Wait(Func<dynamic, bool> match)
        {
            for (var i = 0; i < 200; i++) { foreach (var window in All()) if (match(window)) return window; Thread.Sleep(50); }
            throw new TimeoutException("The Explorer window did not open.");
        }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)] private readonly record struct PropertyKey(Guid Format, int Id);
    [StructLayout(LayoutKind.Sequential, Pack = 4)] private struct SortColumn { public PropertyKey Key; public int Direction; }
    [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IServiceProvider { void QueryService([In] ref Guid service, [In] ref Guid id, [MarshalAs(UnmanagedType.IUnknown)] out object result); }
    [ComImport, Guid("000214E2-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellBrowser
    {
        void _0(); void _1(); void _2(); void _3(); void _4(); void _5(); void _6(); void _7(); void _8(); void _9(); void _10(); void _11();
        void QueryActiveShellView([MarshalAs(UnmanagedType.IUnknown)] out object view);
    }
    [ComImport, Guid("1AF3A467-214F-4298-908E-06B03E0B39F9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFolderView2
    {
        void _0(); void _1(); void _2(); void Item(int index, out nint item); void ItemCount(uint scope, out int count);
        void _5(); void _6(); void _7(); void _8(); void _9(); void _10(); void _11(); void SelectItem(int index, uint flags); void _13();
        void SetGroupBy([In] ref PropertyKey key, [MarshalAs(UnmanagedType.Bool)] bool ascending);
        void _15(); void _16(); void _17(); void _18(); void _19(); void _20(); void _21(); void _22(); void _23();
        void SetSortColumns([In, MarshalAs(UnmanagedType.LPArray)] SortColumn[] columns, int count);
    }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)] private static extern void SHGetNameFromIDList(nint item, uint form, [MarshalAs(UnmanagedType.LPWStr)] out string name);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern nint ShellExecuteW(nint owner, string verb, string file, string? parameters, string? directory, int show);
    [DllImport("user32.dll")] private static extern bool ShowWindow(nint window, int command);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint FindWindowExW(nint parent, nint after, string type, string? title);
    [DllImport("user32.dll")] private static extern nint SendMessageW(nint window, uint message, nint wParam, nint lParam);
}
