import NearsideCore
import NearsideMac
import SwiftUI

/// All of the phone's photos in a window, newest first by month. Nothing is kept on the Mac:
/// pages and thumbnails come from the phone as it scrolls, and are dropped when it closes.
@MainActor
final class PhotosWindowController: NSObject, NSWindowDelegate {
    private let engine: SyncEngine
    private var window: NSWindow?

    init(engine: SyncEngine) {
        self.engine = engine
    }

    func show() {
        // Behind Touch ID, as phone apps are: it all works while the phone is locked.
        Task { @MainActor in
            guard await AuthGate.shared.authenticate(opening: window?.isVisible != true, reason: "show your photos") else { return }
            let window = window ?? makeWindow()
            self.window = window
            engine.library.open()
            window.makeKeyAndOrderFront(nil)
            DockPresence.opened("photos")
        }
    }

    func windowWillClose(_ notification: Notification) {
        DockPresence.closed("photos")
        engine.library.close()
    }

    private func makeWindow() -> NSWindow {
        let window = NSWindow(contentRect: NSRect(x: 0, y: 0, width: 760, height: 600),
                              styleMask: [.titled, .closable, .miniaturizable, .resizable],
                              backing: .buffered, defer: false)
        window.title = "Photos"
        window.isReleasedWhenClosed = false
        window.contentMinSize = NSSize(width: 420, height: 360)
        window.contentView = NSHostingView(rootView: PhotosView(engine: engine).lockCover("show your photos").tint(Theme.accent))
        window.delegate = self
        window.center()
        window.setFrameAutosaveName("Photos")
        return window
    }
}

struct PhotosView: View {
    let engine: SyncEngine
    @State private var opening: Int64?

    private static let side: CGFloat = 112

    var body: some View {
        let library = engine.library
        Group {
            if engine.state != .connected {
                notice("Your phone isn't connected", "Its photos show here once it's back.")
            } else if library.denied {
                notice("Nearside can't see your photos", "Turn on Recent photos in Settings, then open this window again.")
            } else if library.items.isEmpty {
                if library.loading || library.more { ProgressView() } else { notice("No photos on your phone", "Photos and screenshots you take show here.") }
            } else {
                grid(library)
            }
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity)
    }

    private func grid(_ library: PhotoLibrary) -> some View {
        let actions = PhotoActions(engine: engine, opening: $opening)
        let months = Self.months(library.items)
        // Asks for the next page while the last ones scroll into view.
        let nearEnd = Set(library.items.suffix(40).map(\.id))
        return ScrollView {
            LazyVGrid(columns: [GridItem(.adaptive(minimum: Self.side, maximum: Self.side), spacing: 4)],
                      alignment: .leading, spacing: 4, pinnedViews: [.sectionHeaders]) {
                ForEach(months, id: \.title) { month in
                    Section {
                        ForEach(month.photos) { photo in
                            PhotoThumbnail(photo: photo, data: library.thumbnails[photo.id], busy: opening == photo.id, side: Self.side)
                                .photoActions(actions, photo)
                                .onAppear { if nearEnd.contains(photo.id) { library.loadMore() } }
                        }
                    } header: {
                        Text(month.title)
                            .font(.system(size: 13, weight: .semibold))
                            .frame(maxWidth: .infinity, alignment: .leading)
                            .padding(.vertical, 6)
                            .background(.background)
                    }
                }
            }
            .padding(.horizontal, 16)
            .padding(.bottom, 12)
            if library.loading { ProgressView().controlSize(.small).padding(.bottom, 16) }
        }
        .safeAreaInset(edge: .bottom) {
            Text("Drag photos out, or click one to open it.")
                .font(.system(size: 11)).foregroundStyle(.secondary)
                .frame(maxWidth: .infinity)
                .padding(.vertical, 6)
                .background(.bar)
        }
    }

    private func notice(_ title: String, _ detail: String) -> some View {
        VStack(spacing: 6) {
            Text(title).font(.system(size: 15, weight: .semibold))
            Text(detail).font(.system(size: 12)).foregroundStyle(.secondary).multilineTextAlignment(.center)
        }
        .frame(maxWidth: 320)
    }

    struct Month { let title: String; var photos: [PhonePhoto] }

    /// Runs of photos by the month they were added, as listed (newest first).
    static func months(_ photos: [PhonePhoto]) -> [Month] {
        var months: [Month] = []
        let thisYear = Calendar.current.component(.year, from: Date())
        for photo in photos {
            let sameYear = Calendar.current.component(.year, from: photo.date) == thisYear
            let title = photo.date.formatted(sameYear ? .dateTime.month(.wide) : .dateTime.month(.wide).year())
            if months.last?.title == title { months[months.count - 1].photos.append(photo) } else { months.append(Month(title: title, photos: [photo])) }
        }
        return months
    }
}
