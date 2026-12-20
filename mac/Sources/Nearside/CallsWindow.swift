import NearsideCore
import NearsideMac
import SwiftUI

/// Calling from the Mac: recent calls and contacts from the phone, and a keypad. The phone places
/// the call; with Wireless debugging its sound comes to this Mac.
@MainActor
final class CallsWindowController: NSObject, NSWindowDelegate {
    private let engine: SyncEngine
    private var window: NSWindow?

    init(engine: SyncEngine) {
        self.engine = engine
    }

    func show() {
        // Behind Touch ID, as phone apps are: it all works while the phone is locked.
        Task { @MainActor in
            guard await AuthGate.shared.authenticate(opening: window?.isVisible != true, reason: "show your calls and contacts") else { return }
            let window = window ?? makeWindow()
            self.window = window
            engine.phoneBook.isOpen = true
            window.makeKeyAndOrderFront(nil)
            DockPresence.opened("calls")
        }
    }

    func windowWillClose(_ notification: Notification) {
        DockPresence.closed("calls")
        engine.phoneBook.isOpen = false
    }

    private func makeWindow() -> NSWindow {
        let window = NSWindow(contentRect: NSRect(x: 0, y: 0, width: 640, height: 500),
                              styleMask: [.titled, .closable, .miniaturizable, .resizable, .fullSizeContentView],
                              backing: .buffered, defer: false)
        window.title = "Calls"
        window.isReleasedWhenClosed = false
        window.contentMinSize = NSSize(width: 560, height: 420)
        window.contentView = NSHostingView(rootView: CallsView(engine: engine).lockCover("show your calls and contacts").tint(Theme.accent))
        window.delegate = self
        window.center()
        window.setFrameAutosaveName("Calls")
        return window
    }
}

struct CallsView: View {
    let engine: SyncEngine
    @State private var list = CallsList.recents
    @State private var query = ""
    @State private var number = ""

    enum CallsList: Hashable { case recents, contacts }

    private var book: PhoneBook { engine.phoneBook }
    /// Calling from here needs Wireless debugging; the simple setup shows the lists only.
    private var canCall: Bool { engine.canPlaceCalls }

    var body: some View {
        HStack(spacing: 0) {
            VStack(spacing: 0) {
                HStack(spacing: 8) {
                    SegmentedTabs(selection: $list, segments: [
                        .init(value: .recents, title: "Recents", symbol: "clock"),
                        .init(value: .contacts, title: "Contacts", symbol: "person.crop.circle"),
                    ], compact: true)
                    .fixedSize()
                    if list == .contacts {
                        TextField("Search", text: $query)
                            .textFieldStyle(.roundedBorder)
                    }
                    Spacer(minLength: 0)
                }
                .padding(.horizontal, 14)
                .padding(.top, 38)
                .padding(.bottom, 10)
                Divider()
                content
                    .frame(maxWidth: .infinity, maxHeight: .infinity)
            }
            .frame(minWidth: 300)
            Divider()
            Keypad(engine: engine, number: $number, call: call)
                .frame(width: 250)
        }
        .ignoresSafeArea(edges: .top)
        .background(Color(nsColor: .windowBackgroundColor))
    }

    private func call(_ number: String) {
        guard canCall else { return }
        engine.calls.place(number)
    }

    @ViewBuilder private var content: some View {
        if engine.state != .connected {
            ContentUnavailableView("\(engine.phoneName) isn't connected", systemImage: "antenna.radiowaves.left.and.right.slash",
                                   description: Text("Contacts and recent calls appear once the phone is back on the same Wi-Fi."))
        } else if book.needsNewerPhoneApp {
            ContentUnavailableView("Update Nearside on your phone", systemImage: "arrow.down.app",
                                   description: Text("The Nearside app on your \(engine.phoneName) is from before the Calls window."))
        } else if list == .recents {
            recents
        } else {
            contacts
        }
    }

    @ViewBuilder private var recents: some View {
        if let problem = book.recentsProblem {
            ContentUnavailableView("Can't load recent calls", systemImage: "phone.badge.waveform", description: Text(problem))
        } else if !book.recentsLoaded {
            ProgressView("Loading recent calls…")
        } else if book.recents.isEmpty {
            ContentUnavailableView("No recent calls", systemImage: "phone", description: Text("Calls on your phone show up here."))
        } else {
            List(book.recents) { recent in
                let contact: PhoneBook.Contact? = recent.contact.flatMap { book.contacts.indices.contains($0) ? book.contacts[$0] : nil }
                let place: (() -> Void)? = canCall && PhoneCalls.dialable(recent.number) != nil ? { call(recent.number) } : nil
                RecentRow(recent: recent, name: recent.name ?? contact?.name, photo: book.photo(contact?.photo), call: place)
            }
            .listStyle(.inset)
        }
    }

    @ViewBuilder private var contacts: some View {
        if let problem = book.contactsProblem {
            ContentUnavailableView("Can't load contacts", systemImage: "person.crop.circle.badge.exclamationmark", description: Text(problem))
        } else if !book.contactsLoaded {
            ProgressView("Loading contacts…")
        } else {
            let found = book.search(query)
            if found.isEmpty {
                ContentUnavailableView(query.isEmpty ? "No contacts" : "No matches", systemImage: "person.crop.circle",
                                       description: Text(query.isEmpty ? "Contacts with a phone number show up here." : "No contact has that name or number."))
            } else {
                let place: ((String) -> Void)? = canCall ? { call($0) } : nil
                List(found) { contact in
                    ContactRow(contact: contact, photo: book.photo(contact.photo), call: place)
                }
                .listStyle(.inset)
            }
        }
    }
}

private struct RecentRow: View {
    let recent: PhoneBook.RecentCall
    let name: String?
    let photo: Data?
    /// Nil when it can't be called from here (the simple setup, or no number).
    let call: (() -> Void)?

    var body: some View {
        HStack(spacing: 10) {
            Avatar(title: name ?? recent.title, isNumber: name == nil, photo: photo)
            VStack(alignment: .leading, spacing: 2) {
                Text(name ?? recent.title)
                    .font(.system(size: 13, weight: .medium))
                    .foregroundStyle(missed ? .red : .primary)
                    .lineLimit(1)
                HStack(spacing: 4) {
                    Image(systemName: symbol).font(.system(size: 10, weight: .medium))
                    Text(detail).lineLimit(1)
                }
                .font(.system(size: 11.5))
                .foregroundStyle(missed ? AnyShapeStyle(.red.opacity(0.8)) : AnyShapeStyle(.secondary))
            }
            Spacer(minLength: 6)
            Text(Self.when(recent.date))
                .font(.system(size: 11.5))
                .foregroundStyle(.secondary)
            if let call { CallButton(action: call) }
        }
        .padding(.vertical, 2)
        .contentShape(Rectangle())
        .onTapGesture(count: 2) { call?() }
    }

    private var missed: Bool { recent.kind == .missed || recent.kind == .rejected }

    private var symbol: String {
        switch recent.kind {
        case .outgoing: "phone.arrow.up.right"
        case .incoming: "phone.arrow.down.left"
        case .missed, .rejected: "phone.down"
        case .blocked: "nosign"
        case .voicemail: "recordingtape"
        }
    }

    private var detail: String {
        let kind = switch recent.kind {
        case .outgoing: "Outgoing"
        case .incoming: "Incoming"
        case .missed: "Missed"
        case .rejected: "Declined"
        case .blocked: "Blocked"
        case .voicemail: "Voicemail"
        }
        var parts = [kind]
        if name != nil, !recent.number.isEmpty { parts.insert(recent.number, at: 0) }
        if recent.count > 1 { parts.append("\(recent.count) calls") } else if recent.duration > 0 { parts.append(Self.duration(recent.duration)) }
        return parts.joined(separator: ", ")
    }

    static func duration(_ seconds: Int) -> String {
        seconds < 60 ? "\(seconds) s" : seconds < 3600 ? "\(seconds / 60) min" : "\(seconds / 3600) h \(seconds % 3600 / 60) min"
    }

    static func when(_ date: Date) -> String {
        let calendar = Calendar.current
        if calendar.isDateInToday(date) { return date.formatted(date: .omitted, time: .shortened) }
        if calendar.isDateInYesterday(date) { return "Yesterday" }
        if let week = calendar.date(byAdding: .day, value: -6, to: Date()), date > week { return date.formatted(.dateTime.weekday(.wide)) }
        return date.formatted(date: .numeric, time: .omitted)
    }
}

private struct ContactRow: View {
    let contact: PhoneBook.Contact
    let photo: Data?
    /// Nil in the simple setup: the list is to look things up.
    let call: ((String) -> Void)?

    var body: some View {
        HStack(spacing: 10) {
            Avatar(title: contact.name, isNumber: false, photo: photo)
            VStack(alignment: .leading, spacing: 2) {
                Text(contact.name)
                    .font(.system(size: 13, weight: .medium))
                    .lineLimit(1)
                Text(numbersLine)
                    .font(.system(size: 11.5))
                    .foregroundStyle(.secondary)
                    .lineLimit(call == nil ? 3 : 1)
                    .textSelection(.enabled)
            }
            Spacer(minLength: 6)
            if let call {
                let dialable = contact.numbers.filter { PhoneCalls.dialable($0.number) != nil }
                if dialable.count == 1 {
                    CallButton { call(dialable[0].number) }
                } else if dialable.count > 1 {
                    Menu {
                        ForEach(dialable, id: \.self) { n in
                            Button(line(n)) { call(n.number) }
                        }
                    } label: {
                        Image(systemName: "phone.fill")
                    }
                    .menuStyle(.borderlessButton)
                    .menuIndicator(.hidden)
                    .fixedSize()
                    .help("Call \(contact.name)")
                }
            }
        }
        .padding(.vertical, 2)
        .contentShape(Rectangle())
        .onTapGesture(count: 2) {
            if let call, let first = contact.numbers.first(where: { PhoneCalls.dialable($0.number) != nil }) { call(first.number) }
        }
    }

    /// One number, or how many with calling; every number without (the list is for looking them up).
    private var numbersLine: String {
        if contact.numbers.count == 1 || call == nil { return contact.numbers.map(line).joined(separator: "\n") }
        return "\(contact.numbers.count) numbers"
    }

    private func line(_ n: PhoneBook.Number) -> String { n.label.isEmpty ? n.number : "\(n.label), \(n.number)" }
}

private struct CallButton: View {
    let action: () -> Void

    var body: some View {
        Button(action: action) {
            Image(systemName: "phone.fill").font(.system(size: 12))
                .frame(width: 26, height: 26)
                .background(Color.primary.opacity(0.07), in: Circle())
        }
        .buttonStyle(.plain)
        .foregroundStyle(.secondary)
        .help("Call")
    }
}

/// Typing or clicking a number, and the Call button. Only digits and a leading +: codes with * and
/// # change the phone's settings, so they're never sent from here. In the simple setup it's shown
/// dimmed, under a note on getting calling.
private struct Keypad: View {
    let engine: SyncEngine
    @Binding var number: String
    let call: (String) -> Void
    @FocusState private var focused: Bool

    private let keys: [(String, String)] = [("1", ""), ("2", "ABC"), ("3", "DEF"), ("4", "GHI"), ("5", "JKL"), ("6", "MNO"),
                                            ("7", "PQRS"), ("8", "TUV"), ("9", "WXYZ"), ("+", ""), ("0", ""), ("⌫", "")]

    private var allowed: Bool { engine.canPlaceCalls }

    var body: some View {
        VStack(spacing: 14) {
            if !allowed { lockedNote }
            Spacer(minLength: 0)
            VStack(spacing: 14) {
                VStack(spacing: 3) {
                    TextField("Number", text: $number)
                        .textFieldStyle(.plain)
                        .font(.system(size: 22, weight: .regular).monospacedDigit())
                        .multilineTextAlignment(.center)
                        .focused($focused)
                        .onSubmit(placeCall)
                        .onChange(of: number) { _, new in
                            let kept = String(new.filter { $0.isNumber || " +-()".contains($0) }.prefix(24))
                            if kept != new { number = kept }
                        }
                    Text(match ?? " ")
                        .font(.system(size: 11.5))
                        .foregroundStyle(.secondary)
                        .lineLimit(1)
                }
                .padding(.horizontal, 16)
                LazyVGrid(columns: Array(repeating: GridItem(.fixed(56), spacing: 14), count: 3), spacing: 12) {
                    ForEach(keys, id: \.0) { key, letters in
                        KeypadKey(key: key, letters: letters) { press(key) }
                    }
                }
                if let placing = engine.calls.placing {
                    // At once on a click: the phone takes a moment to start the call.
                    VStack(spacing: 4) {
                        HStack(spacing: 8) {
                            ProgressView().controlSize(.small)
                            Text("Calling \(engine.phoneBook.name(for: placing) ?? placing)…")
                                .font(.system(size: 13, weight: .semibold))
                                .lineLimit(1)
                        }
                        Text("Your \(engine.phoneName) is starting the call.")
                            .font(.system(size: 11))
                            .foregroundStyle(.secondary)
                    }
                    .frame(width: 200, height: 44)
                    .background(Color.primary.opacity(0.07), in: RoundedRectangle(cornerRadius: 7, style: .continuous))
                    .transition(.opacity)
                } else {
                    Button(action: placeCall) {
                        Label("Call", systemImage: "phone.fill").frame(width: 160)
                    }
                    .buttonStyle(AccentButtonStyle())
                    .controlSize(.large)
                    .disabled(!canCall)
                    .keyboardShortcut(.defaultAction)
                }
                if allowed {
                    Text("Calls you place here talk through this Mac. Move one to the phone from its card.")
                        .font(.system(size: 11))
                        .foregroundStyle(.secondary)
                        .multilineTextAlignment(.center)
                        .fixedSize(horizontal: false, vertical: true)
                        .padding(.horizontal, 18)
                }
            }
            .disabled(!allowed)
            .opacity(allowed ? 1 : 0.35)
            Spacer(minLength: 0)
        }
        .padding(.vertical, 16)
        .background(Color.primary.opacity(0.03))
        .onAppear { focused = allowed }
    }

    /// Always on top in the simple setup: calling needs Wireless debugging, and the way to it.
    private var lockedNote: some View {
        VStack(alignment: .leading, spacing: 8) {
            Label("Calling needs Wireless debugging", systemImage: "lock.fill")
                .font(.system(size: 12.5, weight: .semibold))
            Text("Your contacts and recent calls work without Wireless debugging. Calling from this Mac, with the sound here, needs it. Your phone stays paired.")
                .font(.system(size: 11.5))
                .foregroundStyle(.secondary)
                .fixedSize(horizontal: false, vertical: true)
            Button("Get More Features…") { LockedPrompt.getMoreFeatures() }
                .buttonStyle(AccentButtonStyle())
        }
        .padding(12)
        .frame(maxWidth: .infinity, alignment: .leading)
        .background(Color.primary.opacity(0.06), in: RoundedRectangle(cornerRadius: 10, style: .continuous))
        .padding(.horizontal, 14)
        .padding(.top, 34)
    }

    private var canCall: Bool { allowed && engine.state == .connected && PhoneCalls.dialable(number) != nil }

    private var match: String? {
        guard number.filter(\.isNumber).count >= 6 else { return nil }
        return engine.phoneBook.name(for: number)
    }

    private func press(_ key: String) {
        if key == "⌫" {
            if !number.isEmpty { number.removeLast() }
        } else if key != "+" || number.isEmpty {
            number.append(key)
        }
    }

    private func placeCall() {
        guard canCall else { return }
        call(number)
    }
}

private struct KeypadKey: View {
    let key: String
    let letters: String
    let action: () -> Void
    @State private var hovering = false

    var body: some View {
        Button(action: action) {
            VStack(spacing: 0) {
                if key == "⌫" {
                    Image(systemName: "delete.left").font(.system(size: 17))
                } else {
                    Text(key).font(.system(size: 22, weight: .regular))
                    Text(letters).font(.system(size: 8.5, weight: .semibold)).foregroundStyle(.secondary).frame(height: 10)
                }
            }
            .frame(width: 56, height: 56)
            .background(Color.primary.opacity(key == "⌫" ? 0 : hovering ? 0.12 : 0.07), in: Circle())
            .contentShape(Circle())
        }
        .buttonStyle(.plain)
        .onHover { hovering = $0 }
        .accessibilityLabel(key == "⌫" ? "Delete" : key)
    }
}
