import NearsideCore
import NearsideMac
import SwiftUI
import UniformTypeIdentifiers

/// The phone's newest photos and screenshots in the panel, and a way to all of them.
struct PhotoStrip: View {
    let engine: SyncEngine
    let seeAll: () -> Void
    @State private var opening: Int64?

    var body: some View {
        let photos = engine.photos
        let actions = PhotoActions(engine: engine, opening: $opening)
        VStack(alignment: .leading, spacing: 6) {
            HStack {
                Text("Recent photos").font(.system(size: 11, weight: .semibold)).foregroundStyle(.secondary)
                Spacer()
                Text("Drag out, or click to open").font(.system(size: 10.5)).foregroundStyle(.tertiary)
                Button("See all", action: seeAll)
                    .buttonStyle(.link).font(.system(size: 11))
                    .help("Browse all the photos on your phone")
            }
            ScrollView(.horizontal, showsIndicators: false) {
                HStack(spacing: 6) {
                    ForEach(photos.items) { photo in
                        PhotoThumbnail(photo: photo, data: photos.thumbnails[photo.id], busy: opening == photo.id, side: 58)
                            .photoActions(actions, photo)
                    }
                }
            }
        }
        .padding(.horizontal, 14)
        .padding(.vertical, 8)
    }
}

/// What a phone photo's tile does, in the strip and in the Photos window: click opens it in
/// Preview, a drag gets the full file (pulled from the phone when it's dropped), the menu saves it.
@MainActor
struct PhotoActions {
    let engine: SyncEngine
    /// The photo being pulled to open (one at a time).
    @Binding var opening: Int64?

    func open(_ photo: PhonePhoto) {
        guard opening == nil else { return }
        opening = photo.id
        Task {
            if let url = await engine.fetchPhoto(photo) {
                // Always in Preview, never whatever app claims the file type.
                let preview = URL(fileURLWithPath: "/System/Applications/Preview.app")
                _ = try? await NSWorkspace.shared.open([url], withApplicationAt: preview, configuration: NSWorkspace.OpenConfiguration())
            }
            opening = nil
        }
    }

    func save(_ photo: PhonePhoto, to directory: FileManager.SearchPathDirectory) {
        let engine = engine
        Pulled.save(to: directory) { await engine.fetchPhoto(photo) }
    }

    func provider(for photo: PhonePhoto) -> NSItemProvider {
        let engine = engine
        return Pulled.provider(name: photo.name) { await engine.fetchPhoto(photo) }
    }
}

/// A file pulled from the phone when it's taken: saved into a folder, or promised to a drag.
@MainActor
enum Pulled {
    /// A copy in that folder (quarantined, as pulled), under a free name; Downloads shows it in Finder.
    static func save(to directory: FileManager.SearchPathDirectory, _ fetch: @escaping @MainActor () async -> URL?) {
        Task {
            guard let url = await fetch(),
                  let folder = FileManager.default.urls(for: directory, in: .userDomainMask).first else { return }
            let name = url.deletingPathExtension().lastPathComponent, ext = url.pathExtension
            var target = folder.appendingPathComponent(url.lastPathComponent)
            var n = 2
            while FileManager.default.fileExists(atPath: target.path) {
                target = folder.appendingPathComponent(ext.isEmpty ? "\(name) (\(n))" : "\(name) (\(n)).\(ext)")
                n += 1
            }
            guard (try? FileManager.default.copyItem(at: url, to: target)) != nil else { return }
            if directory == .downloadsDirectory { NSWorkspace.shared.activateFileViewerSelecting([target]) }
        }
    }

    /// A promise of the file: Finder (or any app) asks for it on drop, and only then is it pulled.
    static func provider(name: String, _ fetch: @escaping @MainActor () async -> URL?) -> NSItemProvider {
        let provider = NSItemProvider()
        let ext = (name as NSString).pathExtension
        // Without the extension: macOS adds the type's own, which made "PXL_1.jpg.jpeg".
        provider.suggestedName = ext.isEmpty ? name : (name as NSString).deletingPathExtension
        let type = UTType(filenameExtension: ext) ?? .data
        provider.registerFileRepresentation(forTypeIdentifier: type.identifier, fileOptions: [], visibility: .all) { done in
            Task { @MainActor in
                if let url = await fetch() {
                    done(url, false, nil)
                } else {
                    done(nil, false, CocoaError(.fileReadUnknown))
                }
            }
            return nil
        }
        return provider
    }
}

extension View {
    func photoActions(_ actions: PhotoActions, _ photo: PhonePhoto) -> some View {
        onTapGesture { actions.open(photo) }
            .onDrag { actions.provider(for: photo) }
            .contextMenu {
                Button("Open") { actions.open(photo) }
                Button("Save to Desktop") { actions.save(photo, to: .desktopDirectory) }
                Button("Save to Downloads") { actions.save(photo, to: .downloadsDirectory) }
            }
            .help("\(photo.name)\(photo.isScreenshot ? " (screenshot)" : "") · \(photo.date.formatted(.relative(presentation: .named)))")
    }
}

struct PhotoThumbnail: View {
    let photo: PhonePhoto
    let data: Data?
    let busy: Bool
    let side: CGFloat

    var body: some View {
        ZStack {
            RoundedRectangle(cornerRadius: 8).fill(.quaternary)
            if let data, let image = NSImage(data: data) {
                Image(nsImage: image).resizable().scaledToFill()
            }
            if busy { ProgressView().controlSize(.small) }
        }
        .frame(width: side, height: side)
        .clipShape(RoundedRectangle(cornerRadius: 8))
        .overlay(RoundedRectangle(cornerRadius: 8).strokeBorder(.primary.opacity(0.08)))
        .contentShape(RoundedRectangle(cornerRadius: 8))
    }
}
