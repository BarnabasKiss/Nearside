import NearsideCore
import NearsideMac
import SwiftUI
import UniformTypeIdentifiers

/// The phone's Download and Documents folders in a window. Read from the phone while it's open;
/// a file is pulled only when it's opened, saved or dragged out.
@MainActor
final class FilesWindowController: NSObject, NSWindowDelegate {
    private let engine: SyncEngine
    private var window: NSWindow?

    init(engine: SyncEngine) {
        self.engine = engine
    }

    func show() {
        // Behind Touch ID, as phone apps are: it all works while the phone is locked.
        Task { @MainActor in
            guard await AuthGate.shared.authenticate(opening: window?.isVisible != true, reason: "show your phone's files") else { return }
            let window = window ?? makeWindow()
            self.window = window
            engine.files.open()
            window.makeKeyAndOrderFront(nil)
            DockPresence.opened("files")
        }
    }

    func windowWillClose(_ notification: Notification) {
        DockPresence.closed("files")
        engine.files.close()
    }

    private func makeWindow() -> NSWindow {
        let window = NSWindow(contentRect: NSRect(x: 0, y: 0, width: 680, height: 520),
                              styleMask: [.titled, .closable, .miniaturizable, .resizable],
                              backing: .buffered, defer: false)
        window.title = "Files"
        window.isReleasedWhenClosed = false
        window.contentMinSize = NSSize(width: 460, height: 320)
        window.contentView = NSHostingView(rootView: FilesView(engine: engine).lockCover("show your phone's files").tint(Theme.accent))
        window.delegate = self
        window.center()
        window.setFrameAutosaveName("Files")
        return window
    }
}

struct FilesView: View {
    let engine: SyncEngine
    @State private var opening: String?
    @State private var selection: Set<String> = []
    @State private var dropping = false

    private var files: PhoneFiles { engine.files }

    var body: some View {
        VStack(spacing: 0) {
            bar
            Divider()
            Group {
                if engine.state != .connected {
                    notice("Your phone isn't connected", "Its files show here once it's back.")
                } else if files.failed {
                    notice("This folder couldn't be read", "It may have been moved or deleted on the phone.")
                } else if files.entries.isEmpty {
                    if files.loading { ProgressView() } else { notice("Nothing here", "Files you download on your phone show here.") }
                } else {
                    list
                }
            }
            .frame(maxWidth: .infinity, maxHeight: .infinity)
            // Files from the Mac dropped here go into the folder shown.
            .overlay {
                if dropping {
                    // Solid, so the words don't sit on the list under them.
                    VStack(spacing: 8) {
                        Image(systemName: "arrow.down.doc").font(.system(size: 26, weight: .medium)).foregroundStyle(Color.accentColor)
                        Text("Drop to copy into \(files.trail.last?.name ?? "this folder")").font(.system(size: 14, weight: .semibold))
                        Text("on your \(engine.phoneName)").font(.system(size: 12)).foregroundStyle(.secondary)
                    }
                    .frame(maxWidth: .infinity, maxHeight: .infinity)
                    .background(Color(nsColor: .windowBackgroundColor), in: RoundedRectangle(cornerRadius: 10, style: .continuous))
                    .overlay(RoundedRectangle(cornerRadius: 10, style: .continuous).strokeBorder(Color.accentColor, lineWidth: 2))
                    .padding(6)
                    .allowsHitTesting(false)
                }
            }
            .onDrop(of: [.fileURL], isTargeted: $dropping) { providers in
                guard engine.state == .connected else { return false }
                let folder = files.folder
                Task { @MainActor in
                    var urls: [URL] = []
                    for provider in providers {
                        if let url = try? await provider.loadItem(forTypeIdentifier: UTType.fileURL.identifier) as? Data,
                           let file = URL(dataRepresentation: url, relativeTo: nil) { urls.append(file) }
                    }
                    if !urls.isEmpty { engine.sendFiles(urls, to: folder) }
                }
                return true
            }
        }
    }

    /// Files from this Mac on their way to the phone.
    private var sending: Int {
        engine.transfers.filter { $0.direction == .toPhone && $0.status == .inProgress }.count
    }

    /// The two folders, where in them, and a way back up.
    private var bar: some View {
        HStack(spacing: 8) {
            SegmentedTabs(selection: Binding(get: { files.root?.path ?? "" }, set: { files.go($0) }), segments: [
                .init(value: PhoneFiles.roots[0].path, title: "Download", symbol: "arrow.down.circle"),
                .init(value: PhoneFiles.roots[1].path, title: "Documents", symbol: "doc"),
            ], compact: true)
            .fixedSize()
            BarButton(symbol: "chevron.left", help: "Back to the folder above", enabled: files.trail.count > 1) { files.up() }
            Text(files.trail.dropFirst().map(\.name).joined(separator: " / "))
                .font(.system(size: 12, weight: .medium))
                .lineLimit(1).truncationMode(.head)
            Spacer()
            if sending > 0 {
                ProgressView().controlSize(.small)
                Text(sending == 1 ? "Sending 1 file" : "Sending \(sending) files").font(.system(size: 12)).foregroundStyle(.secondary)
            } else if files.loading, !files.entries.isEmpty {
                ProgressView().controlSize(.small)
            }
            BarButton(symbol: "arrow.clockwise", help: "Read the folder again") { files.refresh() }
        }
        .padding(.horizontal, 12)
        .padding(.vertical, 8)
        .onChange(of: files.folder) { selection = [] }
    }

    private var list: some View {
        List(files.entries, selection: $selection) { file in
            // The list's own drag (not onDrag, which took the click and delayed selecting).
            row(file)
                .itemProvider { [engine] in
                    file.isFolder ? nil : Pulled.provider(name: file.name) { await engine.fetchFile(file) }
                }
        }
        .listStyle(.inset)
        .contextMenu(forSelectionType: String.self) { paths in
            if let file = only(paths) {
                Button(file.isFolder || file.opensDirectly ? "Open" : "Show in Finder") { open(file) }
                if !file.isFolder {
                    Button("Save to Desktop") { save(file, to: .desktopDirectory) }
                    Button("Save to Downloads") { save(file, to: .downloadsDirectory) }
                }
            }
        } primaryAction: { paths in
            if let file = only(paths) { open(file) } // a double-click, or Return
        }
        .safeAreaInset(edge: .bottom) {
            Text("Double-click to open, or drag files out. Drop files here to copy them to your phone.")
                .font(.system(size: 11)).foregroundStyle(.secondary)
                .frame(maxWidth: .infinity)
                .padding(.vertical, 6)
                .background(.bar)
        }
    }

    private func only(_ paths: Set<String>) -> PhoneFile? {
        guard paths.count == 1, let path = paths.first else { return nil }
        return files.entries.first { $0.path == path }
    }

    private func row(_ file: PhoneFile) -> some View {
        HStack(spacing: 10) {
            Image(nsImage: Self.icon(file)).resizable().frame(width: 22, height: 22)
            Text(file.name).lineLimit(1).truncationMode(.middle)
            Spacer(minLength: 12)
            if opening == file.path { ProgressView().controlSize(.small) }
            Text(file.modified.formatted(date: .abbreviated, time: .shortened))
                .foregroundStyle(.secondary).frame(width: 150, alignment: .trailing)
            Text(file.isFolder ? "" : ByteCountFormatter.string(fromByteCount: file.size, countStyle: .file))
                .foregroundStyle(.secondary).frame(width: 70, alignment: .trailing)
        }
        .font(.system(size: 12.5))
        .padding(.vertical, 2)
    }

    private static func icon(_ file: PhoneFile) -> NSImage {
        if file.isFolder { return NSWorkspace.shared.icon(for: .folder) }
        return NSWorkspace.shared.icon(for: UTType(filenameExtension: (file.name as NSString).pathExtension) ?? .data)
    }

    /// A folder opens here; a file is pulled, then opened in its app, or shown in Finder when
    /// it isn't a document, picture, song or video.
    private func open(_ file: PhoneFile) {
        if file.isFolder { files.go(file.path); return }
        guard opening == nil else { return }
        opening = file.path
        Task {
            if let url = await engine.fetchFile(file) {
                if file.opensDirectly { NSWorkspace.shared.open(url) } else { NSWorkspace.shared.activateFileViewerSelecting([url]) }
            }
            opening = nil
        }
    }

    private func save(_ file: PhoneFile, to directory: FileManager.SearchPathDirectory) {
        let engine = engine
        Pulled.save(to: directory) { await engine.fetchFile(file) }
    }

    private func notice(_ title: String, _ detail: String) -> some View {
        VStack(spacing: 6) {
            Text(title).font(.system(size: 15, weight: .semibold))
            Text(detail).font(.system(size: 12)).foregroundStyle(.secondary).multilineTextAlignment(.center)
        }
        .frame(maxWidth: 320)
    }
}

/// A small icon button in the window's bar, in the panel's soft style.
private struct BarButton: View {
    let symbol: String
    let help: String
    var enabled = true
    let action: () -> Void
    @State private var hovering = false

    var body: some View {
        Button(action: action) {
            Image(systemName: symbol)
                .font(.system(size: 12, weight: .medium))
                .frame(width: 28, height: 24)
                .background(Color.primary.opacity(hovering && enabled ? 0.1 : 0.06), in: RoundedRectangle(cornerRadius: 7, style: .continuous))
                .contentShape(RoundedRectangle(cornerRadius: 7, style: .continuous))
        }
        .buttonStyle(.plain)
        .foregroundStyle(.secondary)
        .disabled(!enabled)
        .opacity(enabled ? 1 : 0.45)
        .onHover { hovering = $0 }
        .help(help)
    }
}
