import NearsideCore
import NearsideMac
import SwiftUI

/// Setup's choice of how to connect, one above the other. The recommended one (Wireless
/// debugging, every feature) is the prominent card; the other is for people who'd rather not turn
/// on developer options. Both list only what differs (what both have is in the page's subtitle):
/// ticked in the recommended card, left out in the other. Plain titles, with
/// the Wireless debugging part underneath, since the term means little to most people.
struct SetupPathChoice: View {
    @Binding var simple: Bool
    /// What only the recommended setup has.
    private let extras = SetupFeature.all(computer: "this Mac").filter { !$0.simple }
    private let columns = [GridItem(.flexible(), alignment: .topLeading), GridItem(.flexible(), alignment: .topLeading)]

    var body: some View {
        VStack(alignment: .leading, spacing: 10) {
            option(simple: false, title: "Recommended setup",
                   subtitle: "With Wireless debugging, a developer option on your phone. Every feature, in a few more steps.") {
                LazyVGrid(columns: columns, alignment: .leading, spacing: 5) {
                    ForEach(extras) { FeatureLine(name: $0.name, included: true) }
                }
            }
            option(simple: true, title: "Without developer options",
                   subtitle: "Without Wireless debugging. The Nearside app on its own, paired with a code, without these:") {
                LazyVGrid(columns: columns, alignment: .leading, spacing: 5) {
                    ForEach(extras) { FeatureLine(name: $0.name, included: false) }
                }
            }
            Text("Wireless debugging only accepts computers you pair, and everything stays encrypted on your Wi-Fi. You can switch later in Settings.")
                .font(.footnote).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
        }
    }

    private func option(simple value: Bool, title: String, subtitle: String,
                        @ViewBuilder list: () -> some View) -> some View {
        let chosen = simple == value
        let recommended = !value
        let shape = RoundedRectangle(cornerRadius: 12, style: .continuous)
        return Button { simple = value } label: {
            VStack(alignment: .leading, spacing: 10) {
                HStack(alignment: .firstTextBaseline, spacing: 10) {
                    Image(systemName: chosen ? "largecircle.fill.circle" : "circle")
                        .font(.system(size: 16))
                        .foregroundStyle(chosen ? Theme.accent : .secondary)
                    VStack(alignment: .leading, spacing: 3) {
                        Text(title).font(recommended ? .title3.weight(.semibold) : .headline)
                        Text(subtitle).font(.callout).foregroundStyle(.secondary)
                            .fixedSize(horizontal: false, vertical: true)
                    }
                }
                list().padding(.leading, 26)
            }
            .padding(recommended ? 16 : 12)
            .frame(maxWidth: .infinity, alignment: .topLeading)
            .background(chosen ? Theme.accent.opacity(recommended ? 0.08 : 0.05) : Color.primary.opacity(0.03), in: shape)
            .overlay(shape.strokeBorder(chosen ? Theme.accent : Color.primary.opacity(0.1), lineWidth: chosen ? 2 : 1))
            .contentShape(shape)
        }
        .buttonStyle(.plain)
        .accessibilityAddTraits(chosen ? .isSelected : [])
    }
}

/// A feature in a setup's list: a green check, or a grey minus for one it leaves out.
private struct FeatureLine: View {
    let name: String
    let included: Bool

    var body: some View {
        HStack(alignment: .firstTextBaseline, spacing: 6) {
            Image(systemName: included ? "checkmark.circle.fill" : "minus.circle.fill")
                .foregroundStyle(.white, included ? Color.green : Color.secondary)
                .font(.system(size: 12))
            Text(name)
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
