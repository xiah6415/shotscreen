import AppKit
import SwiftUI

@MainActor
final class SettingsWindowController: NSObject, NSWindowDelegate {
    private var window: NSWindow?
    private let store: ShortcutStore
    private let clipboard: ClipboardStore
    private let recording: RecordingSettings
    private let updates: UpdateSettings
    private let checkForUpdates: () -> Void

    init(store: ShortcutStore, clipboard: ClipboardStore, recording: RecordingSettings, updates: UpdateSettings,
         checkForUpdates: @escaping () -> Void) {
        self.store = store
        self.clipboard = clipboard
        self.recording = recording
        self.updates = updates
        self.checkForUpdates = checkForUpdates
    }

    func show() {
        if window == nil {
            let window = NSWindow(contentRect: .zero, styleMask: [.titled, .closable], backing: .buffered, defer: false)
            window.title = "拾光設定"
            window.isReleasedWhenClosed = false
            window.delegate = self
            window.contentView = NSHostingView(rootView: SettingsView(store: store, clipboard: clipboard, recording: recording,
                                                                           updates: updates, checkForUpdates: checkForUpdates))
            window.setContentSize(window.contentView?.fittingSize ?? NSSize(width: 460, height: 320))
            window.center()
            self.window = window
        }
        NSApp.activate(ignoringOtherApps: true)
        window?.makeKeyAndOrderFront(nil)
    }

    func windowWillClose(_ notification: Notification) { store.endRecording() }
}

private struct SettingsView: View {
    @ObservedObject var store: ShortcutStore
    @ObservedObject var clipboard: ClipboardStore
    @ObservedObject var recording: RecordingSettings
    @ObservedObject var updates: UpdateSettings
    let checkForUpdates: () -> Void
    @AppStorage(ScreenshotCopyFormat.preferenceKey) private var screenshotCopyFormat = ScreenshotCopyFormat.image.rawValue
    @State private var confirmClear = false
    @State private var launchAtLogin = LaunchAtLogin.isEnabled

    var body: some View {
        ScrollView {
        VStack(alignment: .leading, spacing: 16) {
            Toggle("開機時自動啟動", isOn: Binding(get: { launchAtLogin }, set: { LaunchAtLogin.set($0); launchAtLogin = LaunchAtLogin.isEnabled }))

            Divider()

            Text("快捷鍵").font(.headline)

            Grid(alignment: .leading, horizontalSpacing: 16, verticalSpacing: 10) {
                ForEach(ShortcutAction.allCases, id: \.self) { action in
                    GridRow {
                        Text(action.title)
                        ShortcutRecorder(action: action, store: store)
                        if store.unavailable.contains(action) {
                            Image(systemName: "exclamationmark.triangle.fill")
                                .foregroundStyle(.yellow)
                                .help("這組快捷鍵已被其他程式使用，請換一組。")
                        }
                    }
                }
            }

            VStack(alignment: .leading, spacing: 6) {
                Text("點一下按鈕，再按下新的組合鍵。要包含 ⌘、⌥ 或 ⌃（F1–F12 可以單獨用）。按 Esc 取消，按 ⌫ 清除。")
                Text("⌘⇧3、⌘⇧4、⌘⇧5 是 macOS 內建的截圖快捷鍵。要用的話，先到「系統設定 → 鍵盤 → 鍵盤快速鍵 → 截圖」把系統的關掉。")
            }
            .font(.caption)
            .foregroundStyle(.secondary)
            .fixedSize(horizontal: false, vertical: true)

            HStack {
                Spacer()
                Button("改用 ⌃⇧ 組合") { store.useControlShiftDefaults() }
                    .help("避開 macOS 的截圖鍵，以及 ⌘⇧V、⌘⇧R 這類 App 常用的組合")
                Button("還原預設") { store.resetToDefaults() }
            }

            Divider()

            Text("剪貼簿").font(.headline)
            Picker("截圖複製格式", selection: $screenshotCopyFormat) {
                ForEach(ScreenshotCopyFormat.allCases, id: \.self) { format in
                    Text(format.title).tag(format.rawValue)
                }
            }
            Text("套用到截圖、標註及預覽的複製。自適應可直接貼成 Finder 裡的 PNG 檔；部分程式可能優先當附件，可改用僅圖片。")
                .font(.caption)
                .foregroundStyle(.secondary)
                .fixedSize(horizontal: false, vertical: true)
            Toggle("記錄複製過的文字、圖片和檔案", isOn: $clipboard.isEnabled)
            HStack {
                Picker("最多保留", selection: $clipboard.limit) {
                    ForEach(ClipboardStore.limitOptions, id: \.self) { Text("\($0) 筆").tag($0) }
                }
                .frame(width: 200)
                Spacer()
                Button("清除一般紀錄…") { confirmClear = true }
                    .confirmationDialog("清除所有沒加入常用、也沒有標籤的紀錄？", isPresented: $confirmClear) {
                        Button("清除", role: .destructive) { clipboard.clearUnkept() }
                    } message: {
                        Text("常用和有標籤的會保留。這個動作無法復原。")
                    }
            }
            Text("目前 \(clipboard.items.count) 筆，存在這台 Mac 上，不會上傳。常用和有標籤的紀錄不會被自動清掉。密碼管理工具標為機密的內容不會被記錄。")
                .font(.caption)
                .foregroundStyle(.secondary)

            Divider()

            Text("AI 剪貼記憶").font(.headline)
            Toggle("讓這台 Mac 的 AI agent 讀取剪貼記憶", isOn: $clipboard.agentAccessEnabled)
            HStack {
                Picker("可讀取最近", selection: $clipboard.agentLimit) {
                    ForEach(ClipboardStore.limitOptions, id: \.self) { Text("\($0) 筆").tag($0) }
                }
                .frame(width: 200)
                .disabled(!clipboard.agentAccessEnabled)
                Spacer()
                Button("使用說明") {
                    if let url = Bundle.main.url(forResource: "AgentClipboard", withExtension: "md") { NSWorkspace.shared.open(url) }
                }
            }
            Text("提供文字與圖片的本機唯讀副本，可搜尋文字、標籤與來源程式。關閉會移除副本，不影響原始歷史；圖片內容不會自動辨識成文字。")
                .font(.caption).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
            if let error = clipboard.agentMemoryError {
                Text(error).font(.caption).foregroundStyle(.red)
            }

            Divider()

            Text("錄影").font(.headline)
            HStack(spacing: 20) {
                Picker("畫面更新率", selection: $recording.frameRate) {
                    ForEach(RecordingSettings.frameRates, id: \.self) { Text("\($0) fps").tag($0) }
                }
                .frame(width: 200)
                Toggle("開始前倒數 3 秒", isOn: $recording.countdown)
            }
            HStack(spacing: 20) {
                Toggle("錄進游標", isOn: $recording.showsCursor)
                Toggle("錄系統聲音", isOn: $recording.systemAudio)
                Toggle("錄麥克風", isOn: $recording.microphone)
                    .disabled(!RecordingSettings.microphoneSupported)
                    .help(RecordingSettings.microphoneSupported ? "第一次會請你允許使用麥克風" : "需要 macOS 15 以上")
            }
            Text("影片存成 MP4 放在桌面，錄完可以在預覽卡片匯出 GIF 或動畫 WebP（不含聲音）。")
                .font(.caption)
                .foregroundStyle(.secondary)

            Divider()

            Text("更新").font(.headline)
            HStack {
                Toggle("自動檢查更新", isOn: $updates.automaticallyChecks)
                Spacer()
                Button("立即檢查") { checkForUpdates() }
            }
            Text("目前版本 \(AppVersion.current)。開啟 App 時和每天一次向 GitHub 查詢有沒有新版本，有的話會問你要不要更新。")
                .font(.caption)
                .foregroundStyle(.secondary)
        }
        .padding(20)
        .frame(width: 460)
        }
        .frame(width: 460, height: min(760, (NSScreen.main?.visibleFrame.height ?? 900) - 100))
    }
}

private struct ShortcutRecorder: View {
    let action: ShortcutAction
    @ObservedObject var store: ShortcutStore

    private var isRecording: Bool { store.recordingAction == action }

    var body: some View {
        HStack(spacing: 6) {
            Button {
                if isRecording { store.endRecording() } else { store.beginRecording(action) }
            } label: {
                Text(isRecording ? "請按下組合鍵…" : (store.shortcuts[action]?.displayString ?? "未設定"))
                    .font(.system(size: 13, weight: .medium, design: .rounded))
                    .foregroundStyle(isRecording ? Color.accentColor : (store.shortcuts[action] == nil ? .secondary : .primary))
                    .frame(width: 150, height: 22)
            }
            .buttonStyle(.bordered)

            Button {
                store.set(nil, for: action)
            } label: {
                Image(systemName: "xmark.circle.fill").foregroundStyle(.secondary)
            }
            .buttonStyle(.plain)
            .help("清除")
            .opacity(store.shortcuts[action] == nil || isRecording ? 0 : 1)
            .disabled(store.shortcuts[action] == nil || isRecording)
        }
    }
}
