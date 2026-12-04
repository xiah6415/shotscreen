using SuYanShot.Annotations;
using SuYanShot.Native;
using SuYanShot.Ocr;
using SuYanShot.Recording;
using SuYanShot.Storage;
using SuYanShot.UI;

namespace SuYanShot.Capture;

/// The workflow boundary, as on macOS: get an image from a capture path, copy it to the clipboard, show the preview card.
/// Capture code knows nothing about the clipboard, files or UI.
internal sealed class CaptureCoordinator
{
    private readonly ImageExporter exporter;
    private bool busy;
    private ScrollCaptureSession? scrolling;
    private ScrollCaptureHud? scrollHud;
    private readonly TextRecognitionHud textHud = new();
    private bool recognizing;

    /// A selection overlay, scroll capture or screen recording is in progress (updates wait for it).
    public bool IsCapturing => busy || scrolling != null || IsRecording;

    public RecordingSettings Recording { get; }

    public CaptureCoordinator(ImageExporter exporter, RecordingSettings recording)
    {
        this.exporter = exporter;
        Recording = recording;
    }

    public Task CaptureRegion() => Run(async () =>
    {
        using var desktop = ScreenCapture.FreezeDesktop();
        var result = await SelectionSession.Run(desktop, SelectionMode.Region, Array.Empty<WindowInfo>());
        return result is SelectionResult.Region region ? desktop.Crop(region.ScreenRect) : null;
    });

    public Task CaptureWindow() => Run(async () =>
    {
        // Snapshot the window list before our overlays exist so they can never be picked.
        var windows = WindowList.Snapshot();
        using var desktop = ScreenCapture.FreezeDesktop();
        return await PickWindow(desktop, windows);
    });

    /// All-in-One: adjust a region, then capture it, or switch to window / full-screen capture on the same frozen desktop.
    /// Tab switches to 錄影, where the same region (or a window, or the screen) is recorded instead.
    /// While recording, it stops the recording (as on macOS).
    public Task CaptureAllInOne(bool recordMode = false)
    {
        if (IsRecording) return StopRecording();
        return Run(async () =>
        {
            if (scrolling != null) { await FinishScrolling(); return null; }
            var windows = WindowList.Snapshot();
            using var desktop = ScreenCapture.FreezeDesktop();
            switch (await AllInOneSession.Run(desktop, recordMode))
            {
                case AllInOneAction.Capture capture: return desktop.Crop(capture.ScreenRect);
                case AllInOneAction.Scroll scroll: return StartScrolling(scroll.ScreenRect);
                case AllInOneAction.RecognizeText ocr: return RecognizeTextLater(desktop.Crop(ocr.ScreenRect), ocr.ScreenRect);
                case AllInOneAction.Window: return await PickWindow(desktop, windows);
                case AllInOneAction.FullScreen full: return desktop.Crop(full.Monitor);
                case AllInOneAction.Record record:
                    Later(() => ConfirmRecording(new RecordingTarget.Region(record.ScreenRect), record.ScreenRect, Screen.FromRectangle(record.ScreenRect)));
                    return null;
                case AllInOneAction.RecordWindow:
                    Later(() => RecordPickedWindow(windows));
                    return null;
                case AllInOneAction.RecordFullScreen screen:
                    Later(() => ConfirmRecording(new RecordingTarget.Screen(screen.Monitor), null, Screen.FromRectangle(screen.Monitor)));
                    return null;
                default: return null;
            }
        });
    }

    /// Runs a follow-up flow once the current overlay has finished (and released <see cref="busy"/>).
    private static void Later(Func<Task> flow) =>
        SynchronizationContext.Current!.Post(_ => _ = flow(), null);

    private static async Task<Bitmap?> PickWindow(FrozenDesktop desktop, IReadOnlyList<WindowInfo> windows)
    {
        var result = await SelectionSession.Run(desktop, SelectionMode.Window, windows);
        if (result is not SelectionResult.Window window) return null;
        await Task.Delay(50); // let the overlays disappear before PrintWindow asks the window to repaint
        return ScreenCapture.CaptureWindow(window.Info.Handle, desktop);
    }

    /// OCR: select a region, recognize its text offline and copy it (as on macOS).
    public async Task RecognizeText()
    {
        if (busy || recognizing) return;
        busy = true;
        Bitmap? image = null;
        Rectangle rect = default;
        try
        {
            using var desktop = ScreenCapture.FreezeDesktop();
            if (await SelectionSession.Run(desktop, SelectionMode.Region, Array.Empty<WindowInfo>()) is SelectionResult.Region region)
            {
                rect = region.ScreenRect;
                image = desktop.Crop(rect);
            }
        }
        finally
        {
            busy = false;
        }
        if (image != null) await RecognizeAndCopy(image, rect);
    }

    /// All-in-One hands over the cropped region; recognition runs after the overlay has closed.
    private Bitmap? RecognizeTextLater(Bitmap? image, Rectangle rect)
    {
        if (image != null) _ = RecognizeAndCopy(image, rect);
        return null;
    }

    private async Task RecognizeAndCopy(Bitmap image, Rectangle rect)
    {
        if (recognizing) { image.Dispose(); return; }
        recognizing = true;
        var screen = Screen.FromRectangle(rect);
        textHud.ShowMessage("OCR 辨識中…", screen, working: true);
        try
        {
            var text = await TextRecognitionService.Recognize(image);
            if (text.Length == 0) textHud.ShowMessage("沒有找到文字，請重新框選", screen);
            else if (!ClipboardManager.CopyText(text)) textHud.ShowMessage("無法複製文字，請再試一次", screen);
            else
            {
                CompletionSound.Ocr();
                textHud.ShowMessage("OCR 文字已複製，可以直接貼上", screen);
            }
        }
        catch (TextRecognitionService.NoLanguageException ex)
        {
            textHud.HideNow();
            MessageBox.Show(ex.Message, "拾光", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            textHud.HideNow();
            MessageBox.Show($"文字辨識失敗：{ex.Message}", "拾光", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally
        {
            image.Dispose();
            recognizing = false;
        }
    }

    /// The whole monitor under the pointer, no picker (same as macOS).
    public Task CaptureFullScreen() => Run(() => Task.FromResult<Bitmap?>(ScreenCapture.CaptureRect(ScreenCapture.ScreenUnderCursor().Bounds)));

    public Task CaptureDelayed(int seconds) => Run(async () =>
    {
        if (!await CountdownHud.Run(seconds)) return null;
        await Task.Delay(80); // the HUD is excluded from capture anyway; this just lets its fade finish
        return ScreenCapture.CaptureRect(ScreenCapture.ScreenUnderCursor().Bounds);
    });

    /// Select a region, then the user scrolls while frames are stitched. Running it again finishes the capture (as on macOS).
    public async Task CaptureScrolling()
    {
        if (scrolling != null)
        {
            await FinishScrolling();
            return;
        }
        if (busy) return;
        busy = true;
        Rectangle? region;
        try
        {
            using var desktop = ScreenCapture.FreezeDesktop();
            region = await SelectionSession.Run(desktop, SelectionMode.Region, Array.Empty<WindowInfo>()) is SelectionResult.Region selected ? selected.ScreenRect : null;
        }
        finally
        {
            busy = false;
        }
        if (region is Rectangle rect) StartScrolling(rect);
    }

    /// Always null: the image arrives when the user presses 完成.
    private Bitmap? StartScrolling(Rectangle region)
    {
        if (region.Width < 40 || region.Height < 40) return null; // too small to match frames reliably
        var session = new ScrollCaptureSession(region, progress => scrollHud?.Update(progress));
        scrolling = session;
        scrollHud = new ScrollCaptureHud(region,
            onDone: () => _ = FinishScrolling(),
            onCancel: CancelScrolling,
            onAutoScroll: enabled => session.SetAutoScroll(enabled));
        scrollHud.Show();
        session.Start();
        return null;
    }

    private async Task FinishScrolling()
    {
        if (scrolling is not ScrollCaptureSession session) return;
        scrolling = null;
        scrollHud?.Dispose();
        scrollHud = null;
        if (await session.Finish() is Bitmap image) Deliver(image);
    }

    private void CancelScrolling()
    {
        scrolling?.Cancel();
        scrolling = null;
        scrollHud?.Dispose();
        scrollHud = null;
    }

    private async Task Run(Func<Task<Bitmap?>> capture)
    {
        if (busy) return;
        busy = true;
        Bitmap? image;
        try
        {
            image = await capture();
        }
        catch (Exception ex)
        {
            MessageBox.Show($"截圖失敗：{ex.Message}", "拾光", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        finally
        {
            busy = false;
        }
        if (image != null) Deliver(image);
    }

    private void Deliver(Bitmap image)
    {
        ClipboardManager.Copy(image);
        CompletionSound.Screenshot();
        new FloatingThumbnail(image, exporter, ScreenCapture.ScreenUnderCursor(), OpenEditor).Show();
    }

    /// 標註剪貼簿裡的圖片: opens the editor on an image copied from anywhere (or a copied image file).
    public void AnnotateClipboard()
    {
        if (ClipboardImage.Read() is Bitmap image) OpenEditor(image, DateTime.Now);
        else MessageBox.Show("剪貼簿裡沒有圖片。先複製一張圖片（或在檔案總管複製圖片檔），再試一次。", "拾光", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    /// Opens the editor on an image the caller hands over (for example from clipboard history).
    public void Annotate(Bitmap image) => OpenEditor(image, DateTime.Now);

    private void OpenEditor(Bitmap image, DateTime capturedAt)
    {
        var editor = new AnnotationEditor(image, capturedAt, exporter);
        editor.Show();
        editor.Activate();
    }

    // MARK: Recording

    private ScreenRecorder? recorder;
    private RecordingHud? recordingHud;
    /// Between choosing what to record and the recording running (start bar, countdown, opening the encoder).
    private bool preparingRecording;

    public bool IsRecording => recorder != null || preparingRecording;

    /// Called with true when a recording starts and false when it ends (the tray turns red while recording).
    public event Action<bool>? RecordingChanged;

    /// 框選範圍錄影: All-in-One in 錄影 mode. While recording, stops instead.
    public Task RecordRegion() => CaptureAllInOne(recordMode: true);

    /// Pick a window, then record it (following it as it moves). While recording, stops instead.
    public async Task RecordWindow()
    {
        if (IsRecording) { await StopRecording(); return; }
        if (busy) return;
        await RecordPickedWindow(WindowList.Snapshot());
    }

    /// The monitor under the pointer, after the start bar. While recording, stops instead.
    public Task RecordFullScreen()
    {
        if (IsRecording) return StopRecording();
        if (busy) return Task.CompletedTask;
        var screen = ScreenCapture.ScreenUnderCursor();
        return ConfirmRecording(new RecordingTarget.Screen(screen.Bounds), null, screen);
    }

    private async Task RecordPickedWindow(IReadOnlyList<WindowInfo> windows)
    {
        if (busy || IsRecording) return;
        busy = true;
        IntPtr handle;
        try
        {
            using var desktop = ScreenCapture.FreezeDesktop();
            if (await SelectionSession.Run(desktop, SelectionMode.Window, windows) is not SelectionResult.Window picked) return;
            handle = picked.Info.Handle;
        }
        finally
        {
            busy = false;
        }
        // The window's area of the screen is recorded, so bring it to the front.
        NativeMethods.SetForegroundWindow(handle);
        var bounds = NativeMethods.VisibleBounds(handle);
        NativeMethods.GetWindowThreadProcessId(handle, out var pid);
        string? appName = null;
        try
        {
            using var process = System.Diagnostics.Process.GetProcessById((int)pid);
            appName = RunningApp.DisplayName(process.ProcessName);
        }
        catch (ArgumentException)
        {
        }
        await ConfirmRecording(new RecordingTarget.Window(handle), bounds, Screen.FromRectangle(bounds), appName ?? "這個 App");
    }

    /// Start bar → optional countdown → recording.
    private async Task ConfirmRecording(RecordingTarget target, Rectangle? region, Screen screen, string? windowAppName = null)
    {
        if (IsRecording || busy) return;
        preparingRecording = true;
        try
        {
            if (!await RecordingStartBar.Ask(region, screen, Recording, windowAppName)) return;
            if (Recording.Countdown && !await CountdownHud.Run(3)) return;
            await BeginRecording(target, region, screen);
        }
        finally
        {
            preparingRecording = false;
        }
    }

    private async Task BeginRecording(RecordingTarget target, Rectangle? region, Screen screen)
    {
        ScreenRecorder started;
        try
        {
            var options = Recording.OptionsFor(target);
            started = await ScreenRecorder.Start(target, options, exporter.RecordingPath());
        }
        catch (AudioUnavailableException ex)
        {
            MessageBox.Show(ex.Message, "拾光", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        catch (Exception ex)
        {
            MessageBox.Show($"無法開始錄影：{ex.Message}", "拾光", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        recorder = started;
        var ui = SynchronizationContext.Current!;
        started.Failed += error => ui.Post(_ =>
        {
            if (recorder != started) return;
            _ = CancelRecording();
            MessageBox.Show($"錄影中斷：{error.Message}", "拾光", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }, null);
        // A window recording shows its controls without the border (the window moves).
        recordingHud = new RecordingHud(target is RecordingTarget.Region ? region : null, screen,
            () => started.Elapsed,
            paused => { if (paused) started.Pause(); else started.Resume(); },
            () => _ = StopRecording(),
            () => _ = CancelRecording());
        recordingHud.Show();
        RecordingChanged?.Invoke(true);
    }

    /// Stops, saves the MP4 and shows the preview card.
    public async Task StopRecording()
    {
        if (recorder is not ScreenRecorder current) return;
        recorder = null;
        CloseRecordingHud();
        RecordingChanged?.Invoke(false);
        try
        {
            var path = await current.Stop();
            CompletionSound.Screenshot();
            new RecordingPreview(path, ScreenCapture.ScreenUnderCursor()).Show();
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "拾光", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private async Task CancelRecording()
    {
        if (recorder is not ScreenRecorder current) return;
        recorder = null;
        CloseRecordingHud();
        RecordingChanged?.Invoke(false);
        await current.Cancel();
    }

    private void CloseRecordingHud()
    {
        recordingHud?.Close();
        recordingHud = null;
    }
}
