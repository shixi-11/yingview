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
            void Press(Key key) => viewer.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent, Source = viewer });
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
        Console.WriteLine("Image orientation assertions passed.");
    }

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
