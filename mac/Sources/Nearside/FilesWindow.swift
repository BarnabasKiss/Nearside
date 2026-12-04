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
        let window = window ?? makeWindow()
        self.window = window
        engine.files.open()
        NSApp.activate()
        window.makeKeyAndOrderFront(nil)
    }

    func windowWillClose(_ notification: Notification) {
        engine.files.close()
    }

    private func makeWindow() -> NSWindow {
        let window = NSWindow(contentRect: NSRect(x: 0, y: 0, width: 680, height: 520),
                              styleMask: [.titled, .closable, .miniaturizable, .resizable],
                              backing: .buffered, defer: false)
        window.title = "Files"
        window.isReleasedWhenClosed = false
        window.contentMinSize = NSSize(width: 460, height: 320)
        window.contentView = NSHostingView(rootView: FilesView(engine: engine).tint(Theme.accent))
        window.delegate = self
        window.center()
        window.setFrameAutosaveName("Files")
        return window
    }
}

struct FilesView: View {
    let engine: SyncEngine
    @State private var opening: String?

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
        }
    }

    /// The two folders, where in them, and a way back up.
    private var bar: some View {
        HStack(spacing: 8) {
            Picker("Folder", selection: Binding(get: { files.root?.path ?? "" }, set: { files.go($0) })) {
                ForEach(PhoneFiles.roots, id: \.path) { Text($0.name).tag($0.path) }
            }
            .pickerStyle(.segmented)
            .labelsHidden()
            .fixedSize()
            Button { files.up() } label: { Image(systemName: "chevron.left") }
                .disabled(files.trail.count < 2)
                .help("Back to the folder above")
            Text(files.trail.dropFirst().map(\.name).joined(separator: " / "))
                .font(.system(size: 12, weight: .medium))
                .lineLimit(1).truncationMode(.head)
            Spacer()
            if files.loading, !files.entries.isEmpty { ProgressView().controlSize(.small) }
            Button { files.refresh() } label: { Image(systemName: "arrow.clockwise") }
                .help("Read the folder again")
        }
        .padding(.horizontal, 12)
        .padding(.vertical, 8)
    }

    private var list: some View {
        List(files.entries) { file in
            row(file)
                .contentShape(Rectangle())
                .onTapGesture(count: 2) { open(file) }
                .modifier(FileDrag(file: file, engine: engine))
                .contextMenu {
                    Button(file.isFolder ? "Open" : file.opensDirectly ? "Open" : "Show in Finder") { open(file) }
                    if !file.isFolder {
                        Button("Save to Desktop") { save(file, to: .desktopDirectory) }
                        Button("Save to Downloads") { save(file, to: .downloadsDirectory) }
                    }
                }
        }
        .listStyle(.inset)
        .safeAreaInset(edge: .bottom) {
            Text("Double-click to open, or drag files out.")
                .font(.system(size: 11)).foregroundStyle(.secondary)
                .frame(maxWidth: .infinity)
                .padding(.vertical, 6)
                .background(.bar)
        }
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

/// Files drag out (pulled when dropped); folders don't.
private struct FileDrag: ViewModifier {
    let file: PhoneFile
    let engine: SyncEngine

    func body(content: Content) -> some View {
        if file.isFolder {
            content
        } else {
            content.onDrag { [engine, file] in Pulled.provider(name: file.name) { await engine.fetchFile(file) } }
        }
    }
}
