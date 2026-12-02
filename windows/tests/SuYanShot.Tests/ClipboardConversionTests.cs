using System.Drawing.Imaging;
using SuYanShot.ClipboardHistory;
using Xunit;

namespace SuYanShot.Tests;

public sealed class ClipboardConversionTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "GleanConversionTests", Guid.NewGuid().ToString("N"));

    private (ClipboardStore Store, ClipboardItem Item, byte[] Png) ImageEntry()
    {
        var store = new ClipboardStore(Path.Combine(root, "history"));
        using var image = new Bitmap(37, 21, PixelFormat.Format32bppArgb);
        image.SetPixel(0, 0, Color.FromArgb(128, 255, 0, 0));
        using var stream = new MemoryStream();
        image.Save(stream, ImageFormat.Png);
        var png = stream.ToArray();
        store.Add(new ClipboardSnapshot(ClipboardKind.Image) { Png = png, ImageSize = image.Size });
        return (store, store.Items[0], png);
    }

    private static void OnSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() => { try { action(); } catch (Exception ex) { failure = ex; } });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start(); thread.Join();
        if (failure != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }

    [Fact]
    public void ImageToFileExportsOriginalPngAndSurvivesHistoryDeletion() => OnSta(() =>
    {
        var (store, item, png) = ImageEntry();
        using var transfer = Paster.PrepareConversion(item, store, ClipboardPasteMode.File, Path.Combine(root, "exports"));
        var path = Assert.Single(transfer.Data.GetFileDropList().Cast<string>());
        Assert.Equal(png, File.ReadAllBytes(path));
        Assert.False(transfer.Data.GetDataPresent("PNG", false));
        store.Delete(item.Id);
        Assert.True(File.Exists(path));
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AdaptiveExposesImageAndFileOnOneDataObject(bool fileSource) => OnSta(() =>
    {
        var (store, item, png) = ImageEntry();
        string? original = null;
        if (fileSource)
        {
            original = Path.Combine(root, "original.png"); File.WriteAllBytes(original, png);
            store.Add(new ClipboardSnapshot(ClipboardKind.File) { FilePaths = new() { original } });
            item = store.Items[0];
        }
        using var transfer = Paster.PrepareConversion(item, store, ClipboardPasteMode.Adaptive, Path.Combine(root, "exports"));
        var path = Assert.Single(transfer.Data.GetFileDropList().Cast<string>());
        Assert.True(File.Exists(path));
        if (fileSource) Assert.Equal(original, path);
        var stream = Assert.IsType<MemoryStream>(transfer.Data.GetData("PNG", false));
        using var decoded = new Bitmap(stream);
        Assert.Equal(new Size(37, 21), decoded.Size);
        Assert.InRange(decoded.GetPixel(0, 0).A, 127, 129);
        Assert.True(transfer.Data.GetDataPresent(DataFormats.Bitmap));
    });

    [Fact]
    public void FileToImageHasNoFileDropAndHandlesMissingCorruptAndMultipleFiles() => OnSta(() =>
    {
        var (store, _, png) = ImageEntry();
        var path = Path.Combine(root, "image.png"); File.WriteAllBytes(path, png);
        store.Add(new ClipboardSnapshot(ClipboardKind.File) { FilePaths = new() { path } });
        var item = store.Items[0];
        Assert.True(Paster.CanPasteAsImage(item));
        using (var transfer = Paster.PrepareConversion(item, store, ClipboardPasteMode.Image))
        {
            Assert.True(transfer.Data.GetDataPresent("PNG", false));
            Assert.False(transfer.Data.GetDataPresent(DataFormats.FileDrop));
        }
        File.Delete(path);
        Assert.Throws<FileNotFoundException>(() => Paster.PrepareConversion(item, store, ClipboardPasteMode.Adaptive));
        File.WriteAllText(path, "not an image");
        Assert.ThrowsAny<ArgumentException>(() => Paster.PrepareConversion(item, store, ClipboardPasteMode.Image));
        store.Add(new ClipboardSnapshot(ClipboardKind.File) { FilePaths = new() { path, path } });
        Assert.False(Paster.CanPasteAsImage(store.Items[0]));
        Assert.Throws<IOException>(() => Paster.PrepareConversion(store.Items[0], store, ClipboardPasteMode.Adaptive));
    });

    public void Dispose() { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); }
}
