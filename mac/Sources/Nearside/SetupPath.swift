import NearsideCore
import NearsideMac
import SwiftUI

/// Setup's choice of how to connect. Wireless debugging is the recommended path (every
/// feature); the simple path is for people who'd rather not turn on developer options. Both
/// list every feature, so what the simple one leaves out is plain.
struct SetupPathChoice: View {
    @Binding var simple: Bool
    private let features = SetupFeature.all(computer: "this Mac")

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            HStack(alignment: .top, spacing: 12) {
                option(simple: false, title: "Full setup", badge: "Recommended",
                       text: "Uses Wireless debugging. Safe and secure, with a few more steps to set up.")
                option(simple: true, title: "Simple setup", badge: nil,
                       text: "Just the Nearside app, paired with a code. Quick to set up, with fewer features.")
            }
            Text("Wireless debugging only accepts computers you pair, and everything stays encrypted on your Wi-Fi. You can switch setups later in Settings.")
                .font(.footnote).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
        }
    }

    private func option(simple value: Bool, title: String, badge: String?, text: String) -> some View {
        let chosen = simple == value
        return Button { simple = value } label: {
            VStack(alignment: .leading, spacing: 8) {
                HStack(spacing: 8) {
                    Image(systemName: chosen ? "largecircle.fill.circle" : "circle")
                        .font(.system(size: 16))
                        .foregroundStyle(chosen ? Theme.accent : .secondary)
                    Text(title).font(.headline)
                    if let badge {
                        Text(badge).font(.caption.weight(.semibold))
                            .padding(.horizontal, 7).padding(.vertical, 2)
                            .background(Theme.accent.opacity(0.15), in: Capsule())
                            .foregroundStyle(Theme.accent)
                    }
                }
                Text(text).font(.callout).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
                VStack(alignment: .leading, spacing: 4) {
                    ForEach(features) { feature in
                        FeatureLine(name: feature.name, included: !value || feature.simple)
                    }
                }
                .padding(.top, 2)
                Spacer(minLength: 0)
            }
            .padding(14)
            .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .topLeading)
            .background(Color.primary.opacity(chosen ? 0.07 : 0.03), in: RoundedRectangle(cornerRadius: 12, style: .continuous))
            .overlay(RoundedRectangle(cornerRadius: 12, style: .continuous).strokeBorder(chosen ? Theme.accent.opacity(0.7) : Color.primary.opacity(0.08)))
            .contentShape(RoundedRectangle(cornerRadius: 12, style: .continuous))
        }
        .buttonStyle(.plain)
        .accessibilityAddTraits(chosen ? .isSelected : [])
    }
}

/// A feature in a setup's list: a green check, or a red cross and struck through.
private struct FeatureLine: View {
    let name: String
    let included: Bool

    var body: some View {
        HStack(alignment: .firstTextBaseline, spacing: 6) {
            Image(systemName: included ? "checkmark.circle.fill" : "xmark.circle.fill")
                .foregroundStyle(.white, included ? Color.green : Color.red)
                .font(.system(size: 12))
            Text(name)
                .strikethrough(!included)
                .foregroundStyle(included ? .primary : .secondary)
                .fixedSize(horizontal: false, vertical: true)
        }
        .font(.footnote)
        .accessibilityElement(children: .combine)
        .accessibilityLabel(included ? name : "\(name), not included")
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
                Instruction(number: 2, text: "If you don't have the Nearside app yet, the page has it: download and install it, then come back to the page. If Android blocks the install, the page says what to do.")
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
