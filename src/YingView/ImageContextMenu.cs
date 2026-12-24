using System.Collections.Specialized;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using YingView.Imaging;

namespace YingView;

/// <summary>The image under the pointer. Document is null when only the file is known, such as for a thumbnail.</summary>
internal sealed record ImageTarget(string? Path, ImageDocument? Document = null, Func<Task>? Recycle = null);

/// <summary>Copy and file actions shared by every place that shows an image.</summary>
internal static class ImageContextMenu
{
    /// <summary>Adds a right-click menu that is rebuilt for the current image each time it opens.</summary>
    internal static void Attach(FrameworkElement host, Func<string, string, string> t, Func<ImageTarget?> target, Action<string> report, bool shortcuts = false)
    {
        var menu = new ContextMenu { Background = Brushes.White, Foreground = ViewerTheme.Brush("#20242A") };
        host.ContextMenu = menu;
        host.ContextMenuOpening += (_, e) =>
        {
            if (target() is not { } image) { e.Handled = true; return; }
            Fill(menu, t, image, report, shortcuts);
        };
    }

    private static void Fill(ContextMenu menu, Func<string, string, string> t, ImageTarget image, Action<string> report, bool shortcuts)
    {
        menu.Items.Clear();
        MenuItem Add(string title, string shortcut, Func<Task> action, bool enabled = true)
        {
            var item = new MenuItem { Header = title, InputGestureText = shortcuts ? shortcut : "", IsEnabled = enabled };
            item.Click += async (_, _) => await action();
            menu.Items.Add(item); return item;
        }
        Add(t("复制图片", "Copy image"), "Ctrl+C", () => CopyImageAsync(image, t, report));
        Add(t("复制路径", "Copy file path"), "Ctrl+Shift+C", () => { CopyPath(image.Path!, t, report); return Task.CompletedTask; }, image.Path is not null);
        Add(t("在文件夹中显示", "Show in folder"), "Ctrl+E", () => { ShowInFolder(image.Path!, report); return Task.CompletedTask; }, image.Path is not null);
        if (image.Recycle is not { } recycle) return;
        menu.Items.Add(new Separator());
        Add(t("移入回收站", "Move to Recycle Bin"), "Delete", recycle);
    }

    internal static async Task CopyImageAsync(ImageTarget image, Func<string, string, string> t, Action<string> report)
    {
        try
        {
            if (image.Document is { } shown) Clipboard.SetDataObject(ImageData(shown), true);
            else if (image.Path is { } path)
            {
                using var loaded = await Task.Run(() => ImageLoader.Load(path));
                Clipboard.SetDataObject(ImageData(loaded), true);
            }
            else return;
            report(t("原图已复制，PNG数据保留透明度", "Original image copied, including PNG transparency data"));
        }
        catch (Exception e) { report(t("未能复制图片：", "Could not copy the image: ") + e.Message); }
    }

    internal static void CopyFiles(string[] paths, Func<string, string, string> t, Action<string> report)
    {
        try { Clipboard.SetDataObject(FileData(paths), true); report(t($"已复制 {paths.Length} 张图片", $"{paths.Length} images copied")); }
        catch (Exception e) { report(t("未能复制图片：", "Could not copy the images: ") + e.Message); }
    }

    internal static void CopyPath(string path, Func<string, string, string> t, Action<string> report)
    {
        try { Clipboard.SetText(path); report(t("路径已复制", "File path copied")); } catch (Exception e) { report(e.Message); }
    }

    internal static void ShowInFolder(string path, Action<string> report)
    {
        try { Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { "/select,", path }, UseShellExecute = false }); }
        catch (Exception e) { report(e.Message); }
    }

    internal static DataObject ImageData(ImageDocument document)
    {
        var data = new DataObject(); data.SetImage(document.Frames[0]);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(document.Frames[0]));
        using var png = new MemoryStream(); encoder.Save(png); data.SetData("PNG", new MemoryStream(png.ToArray()));
        return data;
    }

    internal static DataObject FileData(string[] paths)
    {
        var files = new StringCollection(); files.AddRange(paths);
        var data = new DataObject(); data.SetFileDropList(files);
        return data;
    }
}
