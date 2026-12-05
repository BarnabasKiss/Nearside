import NearsideCore
import NearsideMac
import SwiftUI

/// Setup's choice of how to connect. Wireless debugging is the recommended path (every
/// feature), and this page says plainly why it's safe; the simple path is offered for people
/// who'd rather not turn on developer options, with what it leaves out.
struct SetupPathChoice: View {
    @Binding var simple: Bool

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            option(simple: false, title: "Full setup", badge: "Recommended", icon: "checkmark.shield",
                   text: "Every feature, including your phone's apps in windows on this Mac, calls through this Mac's speakers and microphone, and your phone's clipboard as you copy.",
                   points: ["It uses Android's Wireless debugging, which only accepts computers you pair, one by one.",
                            "Everything stays between your phone and this Mac, encrypted, on your Wi-Fi.",
                            "Turn it off any time in your phone's settings."])
            option(simple: true, title: "Simple setup", badge: nil, icon: "iphone",
                   text: "No developer options: install the Nearside app on your phone and scan a code.",
                   points: ["Notifications, texts, calls and phone status.",
                            "Not included: phone apps in windows, call audio on this Mac, the phone's clipboard as you copy.",
                            "You can move to the full setup later, from Settings."])
        }
    }

    private func option(simple value: Bool, title: String, badge: String?, icon: String, text: String, points: [String]) -> some View {
        let chosen = simple == value
        return Button { simple = value } label: {
            HStack(alignment: .top, spacing: 14) {
                Image(systemName: chosen ? "largecircle.fill.circle" : "circle")
                    .font(.system(size: 18))
                    .foregroundStyle(chosen ? Theme.accent : .secondary)
                    .padding(.top, 2)
                VStack(alignment: .leading, spacing: 6) {
                    HStack(spacing: 8) {
                        Label(title, systemImage: icon).font(.headline)
                        if let badge {
                            Text(badge).font(.caption.weight(.semibold))
                                .padding(.horizontal, 7).padding(.vertical, 2)
                                .background(Theme.accent.opacity(0.15), in: Capsule())
                                .foregroundStyle(Theme.accent)
                        }
                    }
                    Text(text).font(.callout).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
                    VStack(alignment: .leading, spacing: 3) {
                        ForEach(points, id: \.self) { point in
                            Label(point, systemImage: "smallcircle.filled.circle").font(.footnote).foregroundStyle(.secondary)
                                .labelStyle(BulletLabel())
                        }
                    }
                }
                Spacer(minLength: 0)
            }
            .padding(14)
            .background(Color.primary.opacity(chosen ? 0.07 : 0.03), in: RoundedRectangle(cornerRadius: 12, style: .continuous))
            .overlay(RoundedRectangle(cornerRadius: 12, style: .continuous).strokeBorder(chosen ? Theme.accent.opacity(0.7) : Color.primary.opacity(0.08)))
            .contentShape(RoundedRectangle(cornerRadius: 12, style: .continuous))
        }
        .buttonStyle(.plain)
        .accessibilityAddTraits(chosen ? .isSelected : [])
    }
}

private struct BulletLabel: LabelStyle {
    func makeBody(configuration: Configuration) -> some View {
        HStack(alignment: .firstTextBaseline, spacing: 6) {
            Text("•")
            configuration.title.fixedSize(horizontal: false, vertical: true)
        }
    }
}

/// The simple setup's pairing: a code for the phone's camera. It opens Nearside's website, which
/// installs the app if needed and opens it; the app asks, and this Mac connects once it's agreed.
struct SimplePairingView: View {
    let engine: SyncEngine

    var body: some View {
        HStack(alignment: .top, spacing: 24) {
            VStack(alignment: .leading, spacing: 14) {
                Instruction(number: 1, text: "Open your phone's **Camera** and point it at this code. Tap the link that appears.")
                Instruction(number: 2, text: "If you don't have the Nearside app yet, the page has it: download and install it, then come back to the page.")
                Instruction(number: 3, text: "Tap **Open Nearside**, then **Pair**.")
                Label("Keep your phone on the same Wi-Fi as this Mac.", systemImage: "wifi")
                    .font(.footnote).foregroundStyle(.secondary)
            }
            VStack(spacing: 10) {
                ZStack {
                    if let offer = engine.directPairing {
                        QRCodeImage(payload: offer.link).id(offer.link)
                    } else {
                        ProgressView()
                    }
                }
                .frame(width: 168, height: 168)
                .padding(12)
                .background(.white, in: RoundedRectangle(cornerRadius: 14, style: .continuous))
                .shadow(color: .black.opacity(0.12), radius: 6, y: 2)
                HStack(spacing: 6) {
                    ProgressView().controlSize(.mini)
                    Text("Waiting for your phone…")
                }
                .font(.footnote).foregroundStyle(.secondary)
            }
        }
        // Waits for the phone only while this page is up.
        .onAppear { engine.startDirectPairing() }
        .onDisappear { if engine.directPairing != nil { engine.cancelDirectPairing() } } // left before the phone paired
    }
}
