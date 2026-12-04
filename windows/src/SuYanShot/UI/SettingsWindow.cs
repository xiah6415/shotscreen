using SuYanShot.App;
using SuYanShot.ClipboardHistory;
using SuYanShot.Recording;
using SuYanShot.Update;
using SuYanShot.Shortcuts;

namespace SuYanShot.UI;

/// 設定: a recorder per action (changes apply immediately), 還原預設, the 剪貼簿 section, and 登入時啟動.
internal sealed class SettingsWindow : Form
{
    private static readonly (ShortcutAction Action, string Title)[] Rows =
    {
        (ShortcutAction.AllInOne, "All-in-One"),
        (ShortcutAction.Region, "框選截圖"),
        (ShortcutAction.Window, "視窗截圖"),
        (ShortcutAction.FullScreen, "全螢幕截圖"),
        (ShortcutAction.Delayed, "延遲截圖（3 秒）"),
        (ShortcutAction.Scroll, "捲動截圖"),
        (ShortcutAction.RecognizeText, "OCR"),
        (ShortcutAction.AnnotateClipboard, "標註剪貼簿裡的圖片"),
        (ShortcutAction.Record, "錄影"),
        (ShortcutAction.Clipboard, "剪貼簿紀錄"),
    };

    private readonly ShortcutStore store;
    private readonly Func<IReadOnlyDictionary<ShortcutAction, KeyShortcut>, IReadOnlySet<ShortcutAction>> applyShortcuts;
    private readonly Dictionary<ShortcutAction, ShortcutRecorder> recorders = new();
    private readonly Dictionary<ShortcutAction, Label> warnings = new();
    private const string DefaultHint = "點一下按鈕，再按下新的組合鍵。要包含 Ctrl、Alt 或 Win（F1–F24 和 PrintScreen 可以單獨用）。按 Esc 取消，按 Backspace 清除。";

    private readonly Label hint = Note(DefaultHint);
    private readonly ClipboardFeature clipboard;
    private readonly Label clipboardInfo = Note("");

    /// <param name="applyShortcuts">Registers the given shortcuts globally and returns the actions Windows refused.</param>
    public SettingsWindow(ShortcutStore store, Func<IReadOnlyDictionary<ShortcutAction, KeyShortcut>, IReadOnlySet<ShortcutAction>> applyShortcuts,
                          ClipboardFeature clipboard, UpdateController updates, RecordingSettings recording)
    {
        this.store = store;
        this.clipboard = clipboard;
        this.applyShortcuts = applyShortcuts;

        Text = "拾光設定";
        Font = new Font("Microsoft JhengHei UI", 9.5f);
        AutoScaleMode = AutoScaleMode.Dpi;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(16);
        KeyPreview = true;

        var layout = new TableLayoutPanel
        {
            AutoSize = true,
            ColumnCount = 3,
            Dock = DockStyle.Fill,
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 190));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 150));

        layout.Controls.Add(Heading("快捷鍵"), 0, 0);
        layout.SetColumnSpan(layout.GetControlFromPosition(0, 0)!, 3);

        var row = 1;
        foreach (var (action, title) in Rows)
        {
            layout.Controls.Add(new Label { Text = title, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 6, 12, 6) }, 0, row);
            var recorder = new ShortcutRecorder { Dock = DockStyle.Fill, Height = 30, Margin = new Padding(0, 3, 0, 3) };
            recorder.Recorded += shortcut => Assign(action, shortcut);
            recorder.RecordingChanged += OnRecordingChanged;
            recorder.Rejected += message => hint.Text = message;
            recorders[action] = recorder;
            layout.Controls.Add(recorder, 1, row);
            var warning = new Label { AutoSize = true, ForeColor = Color.Firebrick, Anchor = AnchorStyles.Left, Margin = new Padding(8, 6, 0, 6) };
            warnings[action] = warning;
            layout.Controls.Add(warning, 2, row);
            row++;
        }

        AddSpanning(layout, hint, row++);
        AddSpanning(layout, Note("要用 PrintScreen 的話，先到 Windows「設定 → 協助工具 → 鍵盤」，把「使用 Print Screen 鍵開啟螢幕擷取」關掉。"), row++);

        var reset = new Button { Text = "還原預設", AutoSize = true, Margin = new Padding(0, 6, 0, 12) };
        reset.Click += (_, _) => Display(store.ResetToDefaults());
        AddSpanning(layout, reset, row++);

        AddSpanning(layout, Heading("剪貼簿"), row++);
        var recordClipboard = new CheckBox { Text = "記錄複製過的文字、圖片和檔案", AutoSize = true, Checked = clipboard.IsEnabled, Margin = new Padding(0, 4, 0, 4) };
        recordClipboard.CheckedChanged += (_, _) => clipboard.IsEnabled = recordClipboard.Checked;
        AddSpanning(layout, recordClipboard, row++);
        layout.Controls.Add(new Label { Text = "最多保留", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 6, 12, 6) }, 0, row);
        var limit = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill, Margin = new Padding(0, 3, 0, 3) };
        limit.Items.AddRange(ClipboardStore.LimitOptions.Select(n => (object)$"{n} 筆").ToArray());
        limit.SelectedIndex = Math.Max(0, Array.IndexOf(ClipboardStore.LimitOptions, clipboard.Limit));
        limit.SelectedIndexChanged += (_, _) => clipboard.Limit = ClipboardStore.LimitOptions[limit.SelectedIndex];
        layout.Controls.Add(limit, 1, row++);
        var clear = new Button { Text = "清除一般紀錄…", AutoSize = true, Margin = new Padding(0, 6, 0, 0) };
        clear.Click += (_, _) =>
        {
            var answer = MessageBox.Show(this, "常用和有標籤的會保留。這個動作無法復原。", "清除一般紀錄？", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
            if (answer == DialogResult.OK) clipboard.Store.ClearUnkept();
        };
        AddSpanning(layout, clear, row++);
        AddSpanning(layout, clipboardInfo, row++);
        clipboard.Store.Changed += UpdateClipboardInfo;
        UpdateClipboardInfo();
        clipboardInfo.Margin = new Padding(0, 6, 0, 12);

        AddSpanning(layout, Heading("錄影"), row++);
        layout.Controls.Add(new Label { Text = "畫面更新率", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 6, 12, 6) }, 0, row);
        var frameRate = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill, Margin = new Padding(0, 3, 0, 3) };
        frameRate.Items.AddRange(RecordingSettings.FrameRates.Select(n => (object)$"{n} fps").ToArray());
        frameRate.SelectedIndex = Math.Max(0, Array.IndexOf(RecordingSettings.FrameRates, recording.FrameRate));
        frameRate.SelectedIndexChanged += (_, _) => recording.FrameRate = RecordingSettings.FrameRates[frameRate.SelectedIndex];
        layout.Controls.Add(frameRate, 1, row++);
        void Toggle(string text, bool value, Action<bool> set)
        {
            var box = new CheckBox { Text = text, AutoSize = true, Checked = value, Margin = new Padding(0, 4, 0, 4) };
            box.CheckedChanged += (_, _) => set(box.Checked);
            AddSpanning(layout, box, row++);
        }
        Toggle("開始前倒數 3 秒", recording.Countdown, v => recording.Countdown = v);
        Toggle("錄進游標", recording.ShowsCursor, v => recording.ShowsCursor = v);
        Toggle("錄系統聲音", recording.SystemAudio, v => recording.SystemAudio = v);
        Toggle("錄麥克風（Windows 隱私權設定要允許桌面應用程式使用麥克風）", recording.Microphone, v => recording.Microphone = v);
        var recordingNote = Note("影片存成 MP4 放在桌面，錄完可以在預覽卡片上轉成 GIF。視窗錄影錄的是視窗在螢幕上的位置，被其他視窗蓋住的部分也會錄進去。");
        recordingNote.Margin = new Padding(0, 6, 0, 12);
        AddSpanning(layout, recordingNote, row++);

        AddSpanning(layout, Heading("一般"), row++);
        var startAtLogin = new CheckBox { Text = "登入 Windows 時自動啟動", AutoSize = true, Checked = StartupRegistration.IsEnabled, Margin = new Padding(0, 4, 0, 4) };
        startAtLogin.CheckedChanged += (_, _) => StartupRegistration.IsEnabled = startAtLogin.Checked;
        AddSpanning(layout, startAtLogin, row++);
        AddSpanning(layout, Note("截圖存檔在桌面，檔名和 Mac 版相同。"), row++);
        var autoUpdate = new CheckBox { Text = "自動檢查更新", AutoSize = true, Checked = updates.AutomaticallyChecks, Margin = new Padding(0, 8, 0, 4) };
        autoUpdate.CheckedChanged += (_, _) => updates.AutomaticallyChecks = autoUpdate.Checked;
        AddSpanning(layout, autoUpdate, row++);
        var checkNow = new Button { Text = "立即檢查更新", AutoSize = true, Margin = new Padding(0, 2, 0, 0) };
        checkNow.Click += (_, _) => updates.CheckNow();
        AddSpanning(layout, checkNow, row++);
        AddSpanning(layout, Note($"目前版本 {AppVersion.Current}。新版發佈在 GitHub，會先確認是同一張憑證簽的才安裝。"), row++);

        var close = new Button { Text = "關閉", AutoSize = true, Anchor = AnchorStyles.Right, Margin = new Padding(0, 12, 0, 0) };
        close.Click += (_, _) => Close();
        layout.Controls.Add(close, 2, row);

        Controls.Add(layout);
        Display(store.Load());
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        // Esc closes the window, except while a recorder is listening (there it only cancels recording).
        if (e.KeyCode == Keys.Escape && !recorders.Values.Any(r => r.IsRecording)) Close();
        base.OnKeyDown(e);
    }

    private void Assign(ShortcutAction action, KeyShortcut? shortcut) => Display(store.Set(action, shortcut));

    private void OnRecordingChanged(bool recording)
    {
        if (recording)
        {
            hint.Text = "請按下新的組合鍵…（Esc 取消，Backspace 清除）";
            applyShortcuts(new Dictionary<ShortcutAction, KeyShortcut>()); // let the keys reach the recorder
        }
        else if (!recorders.Values.Any(r => r.IsRecording))
        {
            hint.Text = DefaultHint;
            Display(store.Load());
        }
    }

    /// Displays and registers the shortcuts, marking any Windows refused.
    private void Display(Dictionary<ShortcutAction, KeyShortcut> shortcuts)
    {
        var failed = applyShortcuts(shortcuts);
        foreach (var (action, recorder) in recorders)
        {
            recorder.Shortcut = shortcuts.TryGetValue(action, out var shortcut) ? shortcut : null;
            warnings[action].Text = failed.Contains(action) ? "⚠ 已被其他程式使用" : "";
        }
    }

    private void UpdateClipboardInfo() =>
        clipboardInfo.Text = $"目前 {clipboard.Store.Items.Count} 筆，存在這台電腦上，不會上傳。常用和有標籤的紀錄不會被自動清掉。密碼管理工具標為機密的內容不會被記錄。";

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        clipboard.Store.Changed -= UpdateClipboardInfo;
        Display(store.Load()); // re-register in case the window closed mid-recording
        base.OnFormClosed(e);
    }

    private static Label Heading(string text) =>
        new() { Text = text, AutoSize = true, Font = new Font("Microsoft JhengHei UI", 10.5f, FontStyle.Bold), Margin = new Padding(0, 4, 0, 8) };

    private static Label Note(string text) =>
        new() { Text = text, AutoSize = true, MaximumSize = new Size(560, 0), ForeColor = SystemColors.GrayText, Margin = new Padding(0, 6, 0, 0) };

    private static void AddSpanning(TableLayoutPanel layout, Control control, int row)
    {
        layout.Controls.Add(control, 0, row);
        layout.SetColumnSpan(control, 3);
    }
}
