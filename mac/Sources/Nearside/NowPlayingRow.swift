import NearsideCore
import SwiftUI

/// What's playing on the phone, under the panel's header: the cover, the title and artist, and
/// the controls. A click on the cover or the title opens the app in a window.
struct NowPlayingRow: View {
    let media: PhoneMedia
    let now: NowPlaying
    let openApp: (String) -> Void

    var body: some View {
        HStack(spacing: 10) {
            Button { openApp(now.package) } label: {
                HStack(spacing: 10) {
                    cover
                    VStack(alignment: .leading, spacing: 1) {
                        Text(now.title)
                            .font(.system(size: 12.5, weight: .semibold))
                            .lineLimit(1)
                        Text(subtitle)
                            .font(.system(size: 11))
                            .foregroundStyle(.secondary)
                            .lineLimit(1)
                    }
                    Spacer(minLength: 4)
                }
                .contentShape(Rectangle())
            }
            .buttonStyle(.plain)
            .help(now.app.isEmpty ? "Open on your Mac" : "Open \(now.app) on your Mac")

            HStack(spacing: 2) {
                if now.can.contains(.prev) {
                    ControlButton(symbol: "backward.fill", help: "Previous") { media.previous() }
                }
                ControlButton(symbol: now.playing ? "pause.fill" : "play.fill", help: now.playing ? "Pause" : "Play", large: true) {
                    media.toggle()
                }
                if now.can.contains(.next) {
                    ControlButton(symbol: "forward.fill", help: "Next") { media.next() }
                }
            }
        }
        .padding(.horizontal, 14)
        .padding(.vertical, 8)
    }

    private var subtitle: String {
        [now.artist, now.app].filter { !$0.isEmpty }.joined(separator: " – ")
    }

    @ViewBuilder private var cover: some View {
        Group {
            if let data = media.art, let image = NSImage(data: data) {
                Image(nsImage: image).resizable().scaledToFill()
            } else {
                Image(systemName: "music.note")
                    .font(.system(size: 14))
                    .foregroundStyle(.secondary)
                    .frame(maxWidth: .infinity, maxHeight: .infinity)
                    .background(Color.primary.opacity(0.07))
            }
        }
        .frame(width: 36, height: 36)
        .clipShape(RoundedRectangle(cornerRadius: 6, style: .continuous))
    }
}

private struct ControlButton: View {
    let symbol: String
    let help: String
    var large = false
    let action: () -> Void
    @State private var hovering = false

    var body: some View {
        Button(action: action) {
            Image(systemName: symbol)
                .font(.system(size: large ? 15 : 12, weight: .medium))
                .frame(width: 30, height: 30)
                .background(Color.primary.opacity(hovering ? 0.1 : 0), in: Circle())
                .contentShape(Circle())
        }
        .buttonStyle(.plain)
        .onHover { hovering = $0 }
        .help(help)
    }
}
