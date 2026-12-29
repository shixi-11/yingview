using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using YingView;

namespace YingView.AppTests;

/// <summary>Rotation and mirroring as drawn on screen, driven through the toolbar button and the keyboard.</summary>
internal static class OrientationAssertions
{
    private const int Side = 400;

    internal static async Task Run(string output)
    {
        void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
        var folder = Path.Combine(output, "orientation"); Directory.CreateDirectory(folder);
        using var source = new HwndSource(new HwndSourceParameters("YingView.App.Tests.Orientation") { Width = 1, Height = 1, WindowStyle = 0 });
        foreach (var (width, height) in new[] { (60, 40), (40, 60) })
        {
            var path = Path.Combine(folder, $"marked-{width}x{height}.png"); SaveMarked(path, width, height);
            var viewer = new MainWindow(new Preferences(Path.Combine(folder, "settings.json")) { Language = "zh", Background = "black" }, []);
            await (Task)typeof(MainWindow).GetMethod("OpenPaths", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(viewer, [new[] { path }])!;
            var surface = (ImageSurface)viewer.FindName("Surface");
            ((Panel)surface.Parent).Children.Remove(surface);
            using var host = new HwndSource(new HwndSourceParameters("YingView.App.Tests.OrientationHost") { Width = Side, Height = Side, WindowStyle = 0 });
            host.RootVisual = surface;
            var rotate = (Button)viewer.FindName("RotateButton");
            void Click() => rotate.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            void Press(Key key) => PressKey(viewer, source, key);
            bool MenuChecked() => ((MenuItem)viewer.FindName("MoreMenu")).Items.OfType<MenuItem>().Single(i => ((string)i.Header).StartsWith("镜像查看")).IsChecked;

            // The marked corner starts top-left. Clockwise turns move it around the image; mirroring starts it top-right.
            string[] upright = ["左上", "右上", "右下", "左下", "左上"], mirrored = ["右上", "右下", "左下", "左上", "右上"];
            foreach (var expected in new[] { upright, mirrored })
            {
                if (expected == mirrored) { Press(Key.H); Check(surface.Mirrored && MenuChecked(), "H must mirror the image and tick the menu item."); }
                for (var turn = 0; turn < expected.Length; turn++)
                {
                    if (turn > 0) Click();
                    var corner = MarkedCorner(surface);
                    Check(corner == expected[turn], $"{width}x{height}, mirrored {surface.Mirrored}, after {turn} clicks: expected {expected[turn]}, drawn {corner}.");
                }
            }
            Press(Key.H);
            Check(!surface.Mirrored && !MenuChecked() && MarkedCorner(surface) == "左上", "Pressing H again must restore the image and clear the menu tick.");
            for (var i = 0; i < 9; i++) Click();
            Check(surface.View.QuarterTurnsClockwise == 1, "Rapid clicks must each turn the image once.");
            host.RootVisual = null;
            viewer.Close();
        }

        var focused = new MainWindow(new Preferences(Path.Combine(folder, "focus.json")) { Language = "zh" }, []);
        foreach (var name in new[] { "FitButton", "ActualButton", "ZoomInButton", "ZoomOutButton", "RotateButton", "FilmstripToggleButton" })
        {
            FocusManager.SetFocusedElement(focused, null);
            ((Button)focused.FindName(name)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(ReferenceEquals(FocusManager.GetFocusedElement(focused), focused.FindName("Surface")), $"{name} must hand the keyboard back to the image.");
        }
        focused.Close();
        await MirrorHint(folder, source, Check);
        Console.WriteLine("Image orientation assertions passed.");
    }

    /// <summary>The mirrored state is announced beside Rotate, never moves the centered tools, and is one click away from normal.</summary>
    private static async Task MirrorHint(string folder, HwndSource source, Action<bool, string> Check)
    {
        var path = Path.Combine(folder, "marked-60x40.png");
        foreach (var (language, scale, compact, theme) in new[] { ("zh", 1.0, false, 0), ("zh", 1.3, true, 1), ("en", 1.0, true, 1), ("en", 1.3, false, 0) })
        {
            var viewer = new MainWindow(new Preferences(Path.Combine(folder, "hint.json")) { Language = language, TextScale = scale, CompactToolbar = compact, Theme = ViewerTheme.BuiltIn[theme] }, []);
            T Part<T>(string name) where T : FrameworkElement => (T)viewer.FindName(name);
            await (Task)typeof(MainWindow).GetMethod("OpenPaths", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(viewer, [new[] { path }])!;
            ImageSurface surface = Part<ImageSurface>("Surface"); Button hint = Part<Button>("MirrorRestoreButton"); Border toast = Part<Border>("Toast"), bar = Part<Border>("Toolbar");
            TextBlock label = Part<TextBlock>("MirrorRestoreLabel"), message = Part<TextBlock>("ToastText"); var icon = Part<FrameworkElement>("MirrorRestoreIcon");
            var hintText = language == "zh" ? "已镜像 · 点此恢复" : "Mirrored · Restore"; var toastText = language == "zh" ? "已镜像 · 按 H 恢复" : "Mirrored · Press H to restore";
            void Click(string name) => Part<Button>(name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            void Press(Key key) => PressKey(viewer, source, key);
            // An unopened window has no layout of its own, so lay its content out directly.
            void LayOut(double width)
            {
                viewer.ApplyResponsiveToolbar(width);
                var content = (Grid)viewer.Content; content.Measure(new Size(width, 600)); content.Arrange(new Rect(0, 0, width, 600)); content.UpdateLayout();
            }
            Rect Bounds(FrameworkElement part) => part.TransformToAncestor(bar).TransformBounds(new Rect(part.RenderSize));
            string Middle() => string.Join(" ", new[] { "FitButton", "ActualButton", "ZoomOutButton", "ZoomLabel", "ZoomInButton", "RotateButton", "DeleteButton" }.Select(n => Bounds(Part<FrameworkElement>(n))).Select(b => FormattableString.Invariant($"{b.X:0.##}+{b.Width:0.##}")));

            foreach (var width in new[] { 720.0, 800, 960, 1040, 1280, 1920 })
            {
                var at = $"{language}, text {scale}, width {width}";
                LayOut(width); var before = Middle();
                Check(bar.ActualWidth == width && hint.Visibility == Visibility.Collapsed, $"{at}: an upright image must show no mirror hint.");
                Press(Key.H); LayOut(width);
                Check(hint.Visibility == Visibility.Visible && (string)hint.ToolTip == hintText && label.Text == hintText, $"{at}: mirroring must show the restore hint.");
                Check(Middle() == before, $"{at}: the hint moved the toolbar from {before} to {Middle()}.");
                Check(label.Visibility != icon.Visibility, $"{at}: the hint must be either text or an icon.");
                if (width == 720) Check(icon.Visibility == Visibility.Visible, $"{at}: a narrow window must use the icon.");
                if (width == 1920) Check(label.Visibility == Visibility.Visible, $"{at}: a wide window must spell the hint out.");
                var box = Bounds(hint);
                Check(box.Left >= Bounds(Part<FrameworkElement>("ViewTools")).Right && box.Right <= Bounds(Part<Button>("RotateButton")).Left && box.Top >= 0 && box.Bottom <= bar.ActualHeight, $"{at}: the hint overlaps its neighbours: {box}.");
                Check(Bounds(Part<Button>("CanvasToggleButton")).Left >= Bounds(Part<FrameworkElement>("ViewTools")).Right - 0.5, $"{at}: the tools beside the hint overlap the centered tools.");
                Check(label.Visibility != Visibility.Visible || label.ActualWidth >= label.DesiredSize.Width && System.Windows.Controls.Primitives.LayoutInformation.GetLayoutClip(label) is null, $"{at}: the hint text is cut off.");
                Check(toast.Visibility == Visibility.Visible && message.Text == toastText, $"{at}: mirroring must explain how to restore.");

                foreach (var rotate in new Action[] { () => Click("RotateButton"), () => Press(Key.R) })
                {
                    toast.Visibility = Visibility.Collapsed; rotate();
                    Check(toast.Visibility == Visibility.Visible && message.Text == toastText, $"{at}: rotating a mirrored image must repeat the reminder.");
                }
                Click("MirrorRestoreButton"); LayOut(width);
                Check(!surface.Mirrored && hint.Visibility == Visibility.Collapsed && toast.Visibility == Visibility.Collapsed && Middle() == before && Part<TextBlock>("CanvasButtonLabel").Visibility == Visibility.Visible, $"{at}: clicking the hint must restore the image and the toolbar.");
                Check(ReferenceEquals(FocusManager.GetFocusedElement(viewer), surface), $"{at}: restoring must hand the keyboard back to the image.");
                Click("RotateButton"); Check(toast.Visibility == Visibility.Collapsed, $"{at}: rotating an upright image must not show the reminder.");
            }
            // The hint adapts while the image stays mirrored, and disappears with the next image.
            Press(Key.H);
            foreach (var width in new[] { 1920.0, 720, 1920 }) { LayOut(width); Check((width == 720 ? icon : label).Visibility == Visibility.Visible, $"{language}: resizing to {width} must adapt the hint."); }
            await (Task)typeof(MainWindow).GetMethod("OpenPaths", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(viewer, [new[] { path }])!;
            LayOut(1920); Check(!surface.Mirrored && hint.Visibility == Visibility.Collapsed && toast.Visibility == Visibility.Collapsed, "Opening an image must clear the mirror hint.");
            viewer.Close();
        }
    }

    private static void PressKey(MainWindow viewer, HwndSource source, Key key)
    {
        SetKeyboardState(new byte[256]); // Only this thread's view: a Ctrl or Alt held by whoever is at the keyboard must not turn H into another shortcut.
        viewer.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent, Source = viewer });
    }
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool SetKeyboardState(byte[] state);

    private static void SaveMarked(string path, int width, int height)
    {
        var pixels = Enumerable.Repeat((byte)255, width * height * 4).ToArray();
        for (var y = 0; y < 12; y++) for (var x = 0; x < 12; x++) pixels[(y * width + x) * 4 + 2] = pixels[(y * width + x) * 4 + 1] = 0;
        using var stream = File.Create(path);
        new PngBitmapEncoder { Frames = { BitmapFrame.Create(BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4)) } }.Save(stream);
    }

    private static string MarkedCorner(ImageSurface surface)
    {
        surface.Measure(new Size(Side, Side)); surface.Arrange(new Rect(0, 0, Side, Side)); surface.UpdateLayout();
        var bitmap = new RenderTargetBitmap(Side, Side, 96, 96, PixelFormats.Pbgra32); bitmap.Render(surface);
        var pixels = new byte[Side * Side * 4]; bitmap.CopyPixels(pixels, Side * 4, 0);
        var view = surface.View;
        string? found = null;
        foreach (var (name, right, bottom) in new[] { ("左上", false, false), ("右上", true, false), ("右下", true, true), ("左下", false, true) })
        {
            var x = (int)(view.OffsetX + view.DisplayWidth * (right ? 0.95 : 0.05)); var y = (int)(view.OffsetY + view.DisplayHeight * (bottom ? 0.95 : 0.05));
            var at = (y * Side + x) * 4;
            if (pixels[at] > 200 && pixels[at + 2] < 60) found = found is null ? name : "多处";
        }
        return found ?? "没有";
    }
}
