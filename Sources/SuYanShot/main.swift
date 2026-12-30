import AppKit
import Darwin

if CommandLine.arguments.dropFirst().first == "--agent-clipboard" {
    exit(ClipboardAgentCLI.run(Array(CommandLine.arguments.dropFirst(2))))
}

let application = NSApplication.shared
MainActor.assumeIsolated {
    let delegate = AppDelegate()
    application.delegate = delegate
    application.run()
}
