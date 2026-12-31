using System.IO;
using System.Runtime.InteropServices;
using YingView.Core;

namespace YingView.Files;

/// <summary>Puts images in the order File Explorer shows them, or in Explorer's name order when it does not show their folder.</summary>
internal static class ExplorerOrder
{
    // Explorer normally answers within milliseconds. A busy Explorer must not hold up the picture list.
    private static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(1);

    /// <param name="opened">The image the user opened. Explorer has it selected, which tells the right window when several show the folder.</param>
    public static string[] Arrange(IEnumerable<string> files, string? opened = null)
    {
        var byName = files.OrderBy(Path.GetFileName, NaturalStringComparer.Explorer).ToArray();
        var folders = byName.Select(Path.GetDirectoryName).Distinct(StringComparer.OrdinalIgnoreCase).Take(2).ToArray();
        return byName.Length < 2 || folders.Length != 1 ? byName : Merge(byName, ReadShownFiles(folders[0]!, opened));
    }

    /// <summary>Files missing from the view, such as those left out by a search or filter, follow the shown ones in name order.</summary>
    internal static string[] Merge(string[] byName, IReadOnlyList<string> shown)
    {
        var positions = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in shown) positions.TryAdd(path, positions.Count);
        return byName.OrderBy(path => positions.GetValueOrDefault(path, int.MaxValue)).ToArray();
    }

    private static IReadOnlyList<string> ReadShownFiles(string folder, string? opened)
    {
        IReadOnlyList<string> shown = [];
        var reader = new Thread(() =>
        {
            try { shown = FindBestView(Path.TrimEndingDirectorySeparator(folder), opened)?.Files() ?? []; }
            catch (Exception) { /* Name order remains available without Explorer. */ }
        }) { IsBackground = true, Name = "Explorer order" };
        reader.SetApartmentState(ApartmentState.STA);
        reader.Start();
        return reader.Join(ReadTimeout) ? shown : [];
    }

    private static View? FindBestView(string folder, string? opened)
    {
        var windows = (IShellWindows)Activator.CreateInstance(Type.GetTypeFromCLSID(new("9BA05972-F6A8-11CF-A442-00A0C90A8F39"), throwOnError: true)!)!;
        var views = new List<View>();
        // Every Explorer tab is a separate entry. The desktop is not part of the list.
        for (var i = 0; i < windows.Count; i++)
        {
            var index = i;
            Add(() => windows.Item(index), desktop: false);
        }
        object location = 0, root = null!;
        Add(() => windows.FindWindowSW(ref location, ref root, 8 /* SWC_DESKTOP */, out _, 1 /* SWFO_NEEDDISPATCH */), desktop: true);
        return views.OrderByDescending(view => opened is not null && view.HasSelected(opened))
            .ThenByDescending(view => view.IsActiveTab).ThenBy(view => view.Depth).FirstOrDefault();

        void Add(Func<object?> find, bool desktop)
        {
            try
            {
                if (find() is { } window && new View(window, desktop) is var view && view.Shows(folder, opened)) views.Add(view);
            }
            catch (Exception) { /* A closing window or a location without files must not hide the other windows. */ }
        }
    }

    private sealed class View
    {
        private readonly IFolderView _view;
        private readonly IntPtr _tab;
        private readonly bool _desktop;

        public View(object window, bool desktop)
        {
            _desktop = desktop;
            Guid topLevelBrowser = new("4C96BE40-915C-11CF-99D3-00AA004AE837"), browserId = typeof(IShellBrowser).GUID;
            ((IServiceProvider)window).QueryService(ref topLevelBrowser, ref browserId, out var service);
            var browser = (IShellBrowser)service;
            browser.GetWindow(out _tab);
            browser.QueryActiveShellView(out var view);
            _view = (IFolderView)view;
        }

        /// <summary>Explorer keeps the active tab in front of its siblings. Every tab counts as visible.</summary>
        public bool IsActiveTab => FindWindowExW(GetAncestor(_tab, 2 /* GA_ROOT */), IntPtr.Zero, "ShellTabWindowClass", null) == _tab;

        /// <summary>Number of windows in front of this one.</summary>
        public int Depth
        {
            get
            {
                var depth = 0;
                for (var window = GetAncestor(_tab, 2 /* GA_ROOT */); (window = GetWindow(window, 3 /* GW_HWNDPREV */)) != IntPtr.Zero;) depth++;
                return depth;
            }
        }

        public bool Shows(string folder, string? opened)
        {
            // The desktop combines the user's own folder with the one shared by all users.
            if (_desktop && Same(Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory))) return true;
            var id = typeof(IPersistFolder2).GUID;
            _view.GetFolder(ref id, out var persist);
            ((IPersistFolder2)persist).GetClassID(out var type);
            // A search or a filter replaces the folder with a result list. It counts when the image was opened from it.
            if (type == SearchResults) return opened is not null && HasSelected(opened);
            ((IPersistFolder2)persist).GetCurFolder(out var item);
            return Same(TakeFilePath(item));
            bool Same(string path) => string.Equals(Path.TrimEndingDirectorySeparator(path), folder, StringComparison.OrdinalIgnoreCase);
        }

        public bool HasSelected(string path) => Items(1 /* SVGIO_SELECTION */).Contains(path, StringComparer.OrdinalIgnoreCase);

        public IReadOnlyList<string> Files() => _desktop ? DesktopItems() : Items(0x80000002 /* SVGIO_FLAG_VIEWORDER | SVGIO_ALLVIEW */);

        private List<string> Items(uint scope)
        {
            var paths = new List<string>();
            var id = typeof(IShellItemArray).GUID;
            if (_view.Items(scope, ref id, out var items) < 0 || items is not IShellItemArray array) return paths;
            array.GetCount(out var count);
            for (uint i = 0; i < count; i++)
            {
                array.GetItemAt(i, out var item);
                if (item.GetDisplayName(FileSystemPath, out var path) >= 0 && path is not null) paths.Add(path);
            }
            return paths;
        }

        /// <summary>Desktop icons can be dragged anywhere, so their position is the order: down each column, then to the right.</summary>
        private List<string> DesktopItems()
        {
            _view.GetSpacing(out var spacing);
            _view.ItemCount(2 /* SVGIO_ALLVIEW */, out var count);
            var items = new List<(int Column, int Top, string Path)>();
            for (var i = 0; i < count; i++)
            {
                _view.Item(i, out var item);
                if (_view.GetItemPosition(item, out var position) < 0) position = default;
                try { items.Add(((int)Math.Round(position.X / (double)Math.Max(1, spacing.X)), position.Y, TakeFilePath(item))); }
                catch (Exception e) when (e is COMException or ArgumentException) { /* This PC and similar icons are not files. */ }
            }
            return items.OrderBy(x => x.Column).ThenBy(x => x.Top).Select(x => x.Path).ToList();
        }

        private static string TakeFilePath(IntPtr item)
        {
            try { SHGetNameFromIDList(item, FileSystemPath, out var path); return path; }
            finally { Marshal.FreeCoTaskMem(item); }
        }
    }

    private const uint FileSystemPath = 0x80058000; // SIGDN_FILESYSPATH
    private static readonly Guid SearchResults = new("B2952B16-0E07-4E5A-B993-58C52CB94CAE");

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, PreserveSig = false)]
    private static extern void SHGetNameFromIDList(IntPtr item, uint form, [MarshalAs(UnmanagedType.LPWStr)] out string name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)] private static extern IntPtr FindWindowExW(IntPtr parent, IntPtr after, string type, string? title);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern IntPtr GetAncestor(IntPtr window, uint kind);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern IntPtr GetWindow(IntPtr window, uint relation);

    // Only the members in use are declared in full. The others keep the native method order.
    [ComImport, Guid("85CB6900-4D95-11CF-960C-0080C7F4EE85"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface IShellWindows
    {
        int Count { get; }
        [return: MarshalAs(UnmanagedType.IDispatch)] object? Item([In] object index);
        void NewEnum(); void Register(); void RegisterPending(); void Revoke(); void OnNavigate(); void OnActivated();
        [return: MarshalAs(UnmanagedType.IDispatch)] object? FindWindowSW([In] ref object location, [In] ref object root, int kind, out int window, int options);
    }

    [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IServiceProvider
    {
        void QueryService([In] ref Guid service, [In] ref Guid id, [MarshalAs(UnmanagedType.IUnknown)] out object result);
    }

    [ComImport, Guid("000214E2-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellBrowser
    {
        void GetWindow(out IntPtr window);
        void ContextSensitiveHelp(); void InsertMenusSB(); void SetMenuSB(); void RemoveMenusSB(); void SetStatusTextSB(); void EnableModelessSB();
        void TranslateAcceleratorSB(); void BrowseObject(); void GetViewStateStream(); void GetControlWindow(); void SendControlMsg();
        void QueryActiveShellView([MarshalAs(UnmanagedType.IUnknown)] out object view);
    }

    [ComImport, Guid("CDE725B0-CCC9-4519-917E-325D72FAB4CE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFolderView
    {
        void GetCurrentViewMode(); void SetCurrentViewMode();
        void GetFolder([In] ref Guid id, [MarshalAs(UnmanagedType.IUnknown)] out object folder);
        void Item(int index, out IntPtr item);
        void ItemCount(uint scope, out int count);
        [PreserveSig] int Items(uint scope, [In] ref Guid id, [MarshalAs(UnmanagedType.IUnknown)] out object? items);
        void GetSelectionMarkedItem(); void GetFocusedItem();
        [PreserveSig] int GetItemPosition(IntPtr item, out Point position);
        void GetSpacing(out Point spacing);
    }

    [ComImport, Guid("1AC3D9F0-175C-11D1-95BE-00609797EA4F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPersistFolder2 { void GetClassID(out Guid type); void Initialize(); void GetCurFolder(out IntPtr item); }

    [ComImport, Guid("B63EA76D-1F85-456F-A19C-48159EFA858B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemArray
    {
        void BindToHandler(); void GetPropertyStore(); void GetPropertyDescriptionList(); void GetAttributes();
        void GetCount(out uint count);
        void GetItemAt(uint index, out IShellItem item);
    }

    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        void BindToHandler(); void GetParent();
        [PreserveSig] int GetDisplayName(uint form, [MarshalAs(UnmanagedType.LPWStr)] out string? name);
    }

    [StructLayout(LayoutKind.Sequential)] private struct Point { public int X, Y; }
}
