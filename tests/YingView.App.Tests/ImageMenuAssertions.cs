using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using YingView;
using YingView.Imaging;
using YingView.Review;

namespace YingView.AppTests;

/// <summary>Right-click menus on images. Never touches the real clipboard or files outside its fixtures.</summary>
internal static class ImageMenuAssertions
{
    internal static async Task Run(string output)
    {
        void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
        var folder = Path.Combine(output, "image-menu"); Directory.CreateDirectory(folder);
        var paths = new[] { "a.png", "b.png" }.Select(n => Path.Combine(folder, n)).ToArray();
        foreach (var path in paths)
        {
            var pixels = new byte[4 * 3 * 4]; pixels[0] = 200; pixels[3] = 128;
            using var stream = File.Create(path);
            new PngBitmapEncoder { Frames = { BitmapFrame.Create(BitmapSource.Create(4, 3, 96, 96, PixelFormats.Bgra32, null, pixels, 16)) } }.Save(stream);
        }
        object? Private(object target, string name) => target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(target);
        bool Open(FrameworkElement host)
        {
            var args = (ContextMenuEventArgs)Activator.CreateInstance(typeof(ContextMenuEventArgs), BindingFlags.Instance | BindingFlags.NonPublic, null, [host, true], null)!;
            host.RaiseEvent(args); return !args.Handled;
        }
        string[] Titles(FrameworkElement host) => host.ContextMenu.Items.OfType<MenuItem>().Select(i => (string)i.Header).ToArray();

        var viewer = new MainWindow(new Preferences(Path.Combine(folder, "settings.json")) { Language = "zh", Filmstrip = true }, []);
        var stage = (FrameworkElement)viewer.FindName("ImageStage");
        Check(!Open(stage), "An empty viewer must not show an image menu.");
        await (Task)typeof(MainWindow).GetMethod("OpenPaths", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(viewer, [paths])!;
        Check(Open(stage) && Titles(stage).SequenceEqual(["复制图片", "复制路径", "在文件夹中显示", "移入回收站"]), "Right-clicking the main image must offer copy, path, folder and recycle actions.");
        Check(stage.ContextMenu.Items.OfType<MenuItem>().All(i => i.IsEnabled && i.InputGestureText != ""), "Main image actions must be enabled and show their shortcuts.");
        await (Task)typeof(MainWindow).GetMethod("BuildThumbnails", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(viewer, null)!;
        var thumbnails = ((StackPanel)viewer.FindName("Thumbnails")).Children.OfType<Button>().ToArray();
        Check(thumbnails.Length == 2 && thumbnails.All(b => Open(b) && Titles(b).SequenceEqual(["复制图片", "复制路径", "在文件夹中显示"])), "Thumbnails must offer copy actions for their own file.");
        viewer.Close();

        var preview = new PhotoPreviewView(paths, paths[0], false, recycle: _ => Task.FromResult(false));
        await preview.LoadCurrentAsync();
        var previewStage = (FrameworkElement)VisualTreeHelper.GetParent((ImageSurface)Private(preview, "_surface")!);
        Check(Open(previewStage) && Titles(previewStage).SequenceEqual(["Copy image", "Copy file path", "Show in folder", "Move to Recycle Bin"]), "The original view must offer image actions.");
        preview.Dispose();

        var review = new ReviewView(paths, paths[0], false);
        await (Task)typeof(ReviewView).GetMethod("LoadPairAsync", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(review, [0, 1])!;
        Check(((ImageSurface[])Private(review, "_surfaces")!).All(s => Open(s) && Titles(s).SequenceEqual(["Copy image", "Copy file path", "Show in folder"])), "Both comparison sides must offer copy actions.");
        review.Dispose();

        var picker = new PhotoSelectionView(paths, paths[0], false, new PhotoSelectionStore(Path.Combine(folder, "favorites.json")), preferences: new Preferences(Path.Combine(folder, "picker.json")));
        Check(Titles((ListBox)Private(picker, "_grid")!).Intersect(["Copy image", "Copy file path", "Show in folder"]).Count() == 3, "The photo grid must offer copy actions.");
        picker.Dispose();

        using var document = ImageLoader.Load(paths[0]);
        var data = ImageContextMenu.ImageData(document);
        var png = new PngBitmapDecoder((Stream)data.GetData("PNG")!, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
        var copied = new byte[4 * 3 * 4]; new FormatConvertedBitmap(png, PixelFormats.Bgra32, null, 0).CopyPixels(copied, 16, 0);
        Check(data.ContainsImage() && png.PixelWidth == 4 && png.PixelHeight == 3 && copied[3] == 128, "Copied image data must keep original pixels and transparency.");
        Check(ImageContextMenu.FileData(paths).GetFileDropList().Cast<string>().SequenceEqual(paths), "Several photos must be copied as files.");
        Console.WriteLine("Image context menu assertions passed.");
    }
}
