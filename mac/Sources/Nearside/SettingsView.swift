import NearsideCore
import NearsideMac
import ServiceManagement
import SwiftUI

/// Settings, in tabs (the same ones as on Windows), in its own window.
struct SettingsView: View {
    let engine: SyncEngine
    let onDone: () -> Void
    let openSetup: () -> Void
    var getMoreFeatures: () -> Void = {}
    var pairSimple: () -> Void = {}
    @State private var confirmSimple = false

    @AppStorage("showArrivalToast") private var showArrivalToast = true
    @State private var phoneAppsAuth = AuthGate.mode
    /// Save Logs is waiting for the phone's part.
    @State private var savingLogs = false
    @AppStorage(PhoneSpotlight.enabledKey) private var phoneAppsInSpotlight = true
    @AppStorage(PhoneAppLaunchers.enabledKey) private var phoneAppLaunchers = false
    @AppStorage("PhoneApps.motion") private var phoneAppsMotion = "smooth"
    @AppStorage(KeyMap.enterSendsKey) private var enterSends = true
    @AppStorage("PhoneApps.notificationClick") private var notificationClick = "mac"
    @AppStorage(PhoneQuality.key) private var phoneQuality = PhoneQuality.auto.rawValue
    @AppStorage(PhoneFrameRate.key) private var phoneFrameRate = 60
    @AppStorage(PhoneSound.key) private var phoneSound = "mac"
    @AppStorage(PhoneSound.microphoneKey) private var phoneMicrophone = true
    @AppStorage(Webcam.frontKey) private var webcamFront = false
    @AppStorage(AppWindowController.keyboardLayoutKey) private var keyboardLayout = ""
    @AppStorage(AppWindowController.returnAfterKey) private var returnAfter = 0
    @State private var phoneLayouts: [String] = []
    @State private var launchAtLogin = SMAppService.mainApp.status == .enabled
    @State private var automaticUpdates = Updates.automaticChecks
    @State private var confirmReset = false
    @State private var permissions = Permissions()
    /// The tab shown, kept between openings.
    @AppStorage("Settings.tab") private var tab = SettingsTab.general.rawValue
    /// Settings → Notifications → Apps, a page of its own (its long list is built only when open).
    @State private var showingApps = false

    var body: some View {
        if showingApps {
            NotificationAppsPage(engine: engine) { showingApps = false }
        } else {
            form
        }
    }

    /// How this Mac reaches the phone, and the way to the other setup.
    @ViewBuilder private var connectionRow: some View {
        if engine.connectionMode == .direct {
            LabeledContent {
                Button("Get More Features…", action: getMoreFeatures).buttonStyle(SecondaryButtonStyle())
            } label: {
                Text("Without Wireless debugging")
                Text(LockedFeatures.explanation)
            }
        } else if confirmSimple {
            HStack {
                Text("Use fewer features, without Wireless debugging?")
                Spacer()
                Button("Cancel") { confirmSimple = false }.buttonStyle(SecondaryButtonStyle())
                Button("Switch") {
                    confirmSimple = false
                    if engine.hasDirectPairing { engine.useSimpleSetup() } else { pairSimple() }
                }
                .buttonStyle(SecondaryButtonStyle())
            }
        } else {
            LabeledContent {
                Button("Use Without Wireless Debugging…") { confirmSimple = true }.buttonStyle(SecondaryButtonStyle())
            } label: {
                Text("With Wireless debugging")
                Text("Without it, Nearside needs no developer options, but leaves out phone apps in windows, call sound on this Mac, the phone's files and the webcam.")
            }
        }
    }

    private var form: some View {
        VStack(spacing: 0) {
            SegmentedTabs(selection: $tab, segments: SettingsTab.allCases.map { .init(value: $0.rawValue, title: $0.title, symbol: $0.symbol) })
                .padding(.horizontal, 16)
                .padding(.top, 12)
                .padding(.bottom, 4)
            Form {
                switch SettingsTab(rawValue: tab) ?? .general {
                case .general: generalTab
                case .notifications: notificationsTab
                case .sharing: sharingTab
                case .phoneApps: phoneAppsTab
                case .phone: phoneTab
                case .help: helpTab
                }
            }
            .formStyle(.grouped)
            .tint(.green) // switches are green when on (the form's only tinted controls)
            .scrollContentBackground(.hidden)
            .onAppear { permissions.startWatching() }
            .onDisappear { permissions.stopWatching() }

            Divider()
            HStack {
                Text("Nearside \(Self.version)")
                    .foregroundStyle(.secondary)
                Spacer()
                Button("Quit \(Flavor.appName)") { NSApp.terminate(nil) }.buttonStyle(SecondaryButtonStyle())
                    .keyboardShortcut("q")
            }
            .font(.system(size: 11))
            .padding(.horizontal, 14)
            .padding(.vertical, 8)
        }
    }

    /// Which features are on, Touch ID, what macOS allows, and the app itself.
    @ViewBuilder private var generalTab: some View {
        // What the panel shows and Nearside does: each feature's own switch. Their details
        // are in the sections below.
        Section {
            Toggle(isOn: Binding(get: { engine.clipboardSync }, set: { engine.clipboardSync = $0 })) {
                Label("Clipboard", systemImage: "doc.on.clipboard")
                Text(engine.hasShell ? "Copy on one device, paste on the other, with a history in the panel."
                     : "Copy here, paste on your phone. From the phone, share text to Nearside; picking up what you copy there needs Wireless debugging.")
            }
            Toggle(isOn: Binding(get: { engine.mirrorNotifications }, set: { engine.mirrorNotifications = $0 })) {
                Label("Notifications", systemImage: "bell")
                Text("Your \(engine.phoneName)'s notifications on this Mac and in the panel. Dismissing one here dismisses it on the phone.")
            }
            Toggle(isOn: Binding(get: { engine.recentPhotos }, set: { engine.recentPhotos = $0 })) {
                Label("Photos", systemImage: "photo.on.rectangle")
                Text("The phone's newest photos in the panel, while it's open. Drag one out to keep it.")
            }
            Toggle(isOn: Binding(get: { engine.textMessages }, set: { engine.textMessages = $0 })) {
                Label("Text messages", systemImage: "message")
                Text("Read and send SMS in the Messages window. RCS chats stay in Google Messages.")
            }
            Toggle(isOn: Binding(get: { engine.showCalls }, set: { engine.showCalls = $0 })) {
                Label("Calls", systemImage: "phone")
                Text(engine.mirrorNotifications
                     ? "Answer or decline phone and app calls here."
                     : "Needs Notifications on: calls come from the phone's call notification.")
            }
            .disabled(!engine.mirrorNotifications)
            Toggle(isOn: Binding(get: { engine.mediaControls }, set: { engine.mediaControls = $0 })) {
                Label("Now playing", systemImage: "play.circle")
                Text("What's playing on the phone, in the panel, with play, pause and skip.")
            }
        } header: {
            Text("Features")
        } footer: {
            Text("Turned off, a feature leaves the panel and nothing of it crosses between your devices.")
                .font(.system(size: 11)).foregroundStyle(.secondary)
        }

        // Every setup: texts, calls, photos and files show here as phone apps do.
        Section("Privacy") {
            Picker(selection: Binding(get: { phoneAppsAuth }, set: { mode in
                Task { @MainActor in
                    if await AuthGate.shared.changeMode(to: mode) { phoneAppsAuth = mode }
                }
            })) {
                ForEach(AuthGate.Mode.allCases, id: \.self) { Text($0.title).tag($0) }
            } label: {
                Text("Ask for Touch ID")
                Text("Your texts, calls, photos, files and phone apps work while your phone is locked, so your Mac asks before showing them.")
            }
        }

        Section {
            ForEach(Permissions.kinds) { PermissionRow(permissions: permissions, kind: $0) }
        } header: {
            Text("Permissions")
        } footer: {
            Text("What macOS lets Nearside do. If something stops working, check here first.")
        }

        Section("General") {
            Toggle("Open at login", isOn: $launchAtLogin)
                .onChange(of: launchAtLogin) { _, enabled in
                    do {
                        if enabled { try SMAppService.mainApp.register() } else { try SMAppService.mainApp.unregister() }
                    } catch {
                        launchAtLogin = SMAppService.mainApp.status == .enabled
                    }
                }
            LabeledContent {
                Button("Check for Updates…") { Updates.checkNow() }.buttonStyle(SecondaryButtonStyle())
                    .disabled(!Updates.available)
            } label: {
                Text("Nearside \(Self.version)")
                Text(Updates.available ? "Updates install with your OK." : "Development builds don't update themselves.")
            }
            if Updates.available {
                Toggle("Check for updates automatically", isOn: $automaticUpdates)
                    .onChange(of: automaticUpdates) { _, on in Updates.automaticChecks = on }
            }
        }

    }

    /// Notifications, calls and what's playing.
    @ViewBuilder private var notificationsTab: some View {
        Section("Notifications") {
            NotificationAppsRow(engine: engine) { showingApps = true }
            if engine.isAvailable(.phoneApps) {
                Picker(selection: $notificationClick) {
                    Text("On your phone").tag("phone")
                    Text("On this Mac").tag("mac")
                } label: {
                    Text("Clicking a notification opens it")
                    Text("Either way, “Open on Mac” in a notification’s options opens it in a window here.")
                }
            } else {
                LabeledContent {
                    Button("Get More Features…", action: getMoreFeatures).buttonStyle(SecondaryButtonStyle())
                } label: {
                    Label("Clicking a notification opens it on your phone", systemImage: "lock.fill")
                    Text("Opening it here, in a window, needs Wireless debugging.")
                }
            }
        }
        .disabled(!engine.mirrorNotifications)

        Section("Calls") {
            Toggle(isOn: Binding(get: { engine.ringOnMac }, set: { engine.ringOnMac = $0 })) {
                Text("Ring on this Mac")
                Text("A soft ring while a call comes in.")
            }
            .disabled(!engine.mirrorNotifications || !engine.showCalls)
        }

        Section("Now playing") {
            Toggle(isOn: Binding(get: { engine.mediaKeys }, set: { engine.mediaKeys = $0 })) {
                Text("Use the Mac's media keys and Control Center")
                Text("While your phone plays, the play and skip keys control it. A minute after it stops, they're the Mac's again.")
            }
            .disabled(!engine.mediaControls)
        }

    }

    /// The clipboard and screenshots, both ways.
    @ViewBuilder private var sharingTab: some View {
        Section("Clipboard") {
            Toggle(isOn: $showArrivalToast) {
                Text("Pop-up when a clip arrives")
                Text("A card slides in at the top right when you copy on your \(engine.phoneName).")
            }
            Picker("Keep in history", selection: Binding(get: { engine.historyLimit }, set: { engine.historyLimit = $0 })) {
                Text("50 items").tag(50)
                Text("200 items").tag(200)
                Text("500 items").tag(500)
            }
            LabeledContent("Saved items", value: engine.history.items.count.formatted())
        }
        .disabled(!engine.clipboardSync)

        if engine.state == .connected, engine.clipboardToastHidden != nil || !engine.hasShell {
            Section("On the phone") {
                if !engine.hasShell { LockedRow(action: getMoreFeatures) }
                Toggle(isOn: Binding(get: { engine.clipboardToastHidden ?? false },
                                     set: { engine.setClipboardToastHidden($0) })) {
                    Text("Hide \u{201C}pasted from your clipboard\u{201D} on the phone")
                    Text("Android's own phone-wide switch: with it off, you also won't see when other apps read your clipboard.")
                }
                .disabled(!engine.hasShell)
            }
        }

        Section("Screenshots") {
            Toggle(isOn: Binding(get: { engine.screenshotsToMac }, set: { engine.screenshotsToMac = $0 })) {
                Text("New phone screenshots go to this Mac")
                Text("Each one lands in Downloads.")
            }
            Toggle(isOn: Binding(get: { engine.screenshotsToPhone }, set: { engine.screenshotsToPhone = $0 })) {
                Text("Mac screenshots go to the phone")
                Text("Into Pictures/Nearside, where the phone's gallery shows them.")
            }
        }

    }

    /// Phone apps in windows, and the phone as a webcam.
    @ViewBuilder private var phoneAppsTab: some View {
        Section("Phone apps") {
        if !engine.isAvailable(.phoneApps) { LockedRow(action: getMoreFeatures) }
        Group {
            Toggle(isOn: $phoneAppsInSpotlight) {
                Text("Show in Spotlight")
                Text("Find your phone's apps in Spotlight and open them here.")
            }
            .onChange(of: phoneAppsInSpotlight) { _, on in
                if on { PhoneWindowManager.shared?.library.refresh() } else { PhoneSpotlight.remove() }
            }
            Toggle(isOn: $phoneAppLaunchers) {
                Text("Add to Applications")
                Text("For Raycast, Alfred and Launchpad: each phone app becomes a small app in Applications › Nearside Phone Apps that opens it here.")
            }
            .onChange(of: phoneAppLaunchers) { _, on in
                if !on { PhoneAppLaunchers.removeAll() }
                PhoneWindowManager.shared?.indexApps() // the launchers, and Spotlight's entries follow
            }
            Toggle(isOn: $enterSends) {
                Text("Return sends messages")
                Text("In chat apps like WhatsApp and Messenger, Return taps the app's Send button; Shift-Return makes a new line. Your phone looks at the box you're typing in to find the button, and nothing else.")
            }
            Picker(selection: $phoneAppsMotion) {
                Text("Smooth").tag("smooth")
                Text("Responsive").tag("responsive")
            } label: {
                Text("Motion")
                Text(phoneAppsMotion == "responsive"
                     ? "Less delay; some frames are skipped when Wi-Fi is uneven."
                     : "Frames shown evenly, with only as much delay as the connection needs. For windows opened from now on.")
            }
            Picker(selection: $phoneQuality) {
                ForEach(PhoneQuality.allCases, id: \.self) { Text($0.title).tag($0.rawValue) }
            } label: {
                Text("Quality")
                Text((PhoneQuality(rawValue: phoneQuality) ?? .auto).detail + " For windows opened from now on.")
            }
            Picker(selection: $phoneFrameRate) {
                ForEach(PhoneFrameRate.choices, id: \.self) { Text("\($0) fps").tag($0) }
            } label: {
                Text("Frame rate")
                Text(phoneFrameRate > 60
                     ? "Smoother scrolling on a fast screen; needs good Wi-Fi and Android 14 or later. For windows opened from now on."
                     : "For windows opened from now on.")
            }
            Picker(selection: $phoneSound) {
                Text("On this Mac").tag("mac")
                Text("On your phone").tag("phone")
            } label: {
                Text("Play sound")
                Text("For windows opened from now on.")
            }
            Toggle(isOn: $phoneMicrophone) {
                Text("Use this Mac's microphone")
                Text("While an app in a window records, for a call or a voice message. Off: it records from your phone.")
            }
            .disabled(phoneSound == "phone")
            Picker(selection: $keyboardLayout) {
                Text("Same as this Mac").tag("")
                ForEach(phoneLayouts, id: \.self) { Text($0).tag($0) }
            } label: {
                Text("Keyboard layout")
                Text("The layout phone apps use for what you type here.")
            }
            .task {
                if let layouts = await engine.phoneKeyboardLayouts() {
                    phoneLayouts = keyboardLayout.isEmpty || layouts.contains(keyboardLayout) ? layouts : [keyboardLayout] + layouts
                } else if !keyboardLayout.isEmpty {
                    phoneLayouts = [keyboardLayout]
                }
            }
            .onChange(of: keyboardLayout) { _, _ in
                NotificationCenter.default.post(name: PhoneWindowManager.keyboardLayoutSettingChanged, object: nil)
            }
            Picker(selection: $returnAfter) {
                Text("Never").tag(0)
                ForEach([5, 15, 30, 60], id: \.self) { Text("After \($0) minutes").tag($0) }
            } label: {
                Text("Return hidden apps to the phone")
                Text("When a window stays minimised or out of sight that long, its app goes back to your phone.")
            }
            LabeledContent {
                ShortcutRecorder()
            } label: {
                Text("Open the launcher")
                Text("From anywhere. Use ⌘ or ⌃ with a key.")
            }
        }
        .disabled(!engine.isAvailable(.phoneApps))
        }

        if let webcam = Webcam.shared {
            Section("Phone camera") {
                if !engine.isAvailable(.webcam) { LockedRow(action: getMoreFeatures) }
                Toggle(isOn: Binding(get: { webcam.enabled }, set: { webcam.enabled = $0 })) {
                    Text("Use your phone as a webcam")
                    Text(webcam.status.isEmpty
                         ? "“Nearside Camera” in FaceTime, Zoom and browsers. The phone's camera is on only while an app uses it."
                         : webcam.status)
                }
                .disabled(!engine.isAvailable(.webcam))
                Picker(selection: $webcamFront) {
                    Text("Back").tag(false)
                    Text("Front").tag(true)
                } label: {
                    Text("Camera")
                    Text("The back camera is the better one. Takes effect the next time an app starts it.")
                }
                .disabled(!webcam.enabled || !engine.isAvailable(.webcam))
            }
        }

    }

    /// The paired phone: its setup, battery and other computers.
    @ViewBuilder private var phoneTab: some View {
        Section("Phone") {
            LabeledContent("Paired with", value: engine.state == .needsSetup ? "Nothing yet" : engine.phoneName)
            if engine.state != .needsSetup { connectionRow }
            Toggle(isOn: Binding(get: { engine.lowBatteryAlert }, set: { engine.lowBatteryAlert = $0 })) {
                Text("Notify when the battery is low")
                Text("Once, at \(PhoneStatus.LowBatteryAlert.threshold)%, unless it's charging.")
            }
            if engine.state != .needsSetup, engine.connectionMode == .direct {
                LabeledContent("Several computers", value: "Every computer paired this way can use the phone at once.")
            } else if engine.state != .needsSetup {
                // Kept on the phone: the same switch shows on every computer paired with it.
                Toggle(isOn: Binding(get: { engine.sharedPhone ?? false }, set: { engine.setSharedPhone($0) })) {
                    Text("Use this phone on several computers at once (experimental)")
                    Text("Applies to every computer paired with this phone, and to all their windows and sessions. Off, the phone works with one computer at a time. While it's on, Nearside logs more about it, so problems can be found.")
                }
                .disabled(engine.state != .connected || engine.sharedPhone == nil)
                if engine.sharedPhone == true, !engine.otherComputers.isEmpty {
                    LabeledContent("Also connected", value: ListFormatter.localizedString(byJoining: engine.otherComputers))
                }
            }
            if engine.state == .connected {
                LabeledContent("Phone app") {
                    Label(engine.appLinked ? "Linked" : "Not linked",
                          systemImage: engine.appLinked ? "checkmark.circle.fill" : "exclamationmark.circle")
                        .foregroundStyle(engine.appLinked ? .green : .orange)
                }
            }
            if engine.state != .needsSetup {
                if confirmReset {
                    HStack {
                        Text("Forget \(engine.phoneName)?")
                        Spacer()
                        Button("Cancel") { confirmReset = false }.buttonStyle(SecondaryButtonStyle())
                        Button("Forget", role: .destructive) {
                            confirmReset = false
                            engine.resetSetup()
                            onDone()
                            openSetup()
                        }
                        .buttonStyle(SecondaryButtonStyle())
                    }
                } else {
                    Button("Set Up a Phone Again…") { confirmReset = true }.buttonStyle(SecondaryButtonStyle())
                }
            }
        }
    }

    /// Guides on the website, and logs for a bug report.
    @ViewBuilder private var helpTab: some View {
        // Short guides on the website: setup on some phones, and fixing common problems.
        Section("Guides") {
            ForEach(Guide.all) { guide in
                Button { NSWorkspace.shared.open(guide.url) } label: {
                    HStack {
                        VStack(alignment: .leading, spacing: 2) {
                            Text(guide.title).foregroundStyle(.primary)
                            Text(guide.summary).font(.system(size: 11.5)).foregroundStyle(.secondary)
                        }
                        Spacer()
                        Image(systemName: "arrow.up.forward.square").foregroundStyle(.secondary)
                    }
                    .contentShape(Rectangle())
                }
                .buttonStyle(.plain)
                .help("Opens in your browser")
            }
        }

        Section("Bug reports") {
            LabeledContent {
                Button(savingLogs ? "Saving…" : "Save Logs…") {
                    savingLogs = true
                    Task { await LogExport.save(engine: engine); savingLogs = false }
                }
                .buttonStyle(SecondaryButtonStyle())
                .disabled(savingLogs)
            } label: {
                Text("Logs for a bug report")
                Text("What Nearside did since it started on this Mac and the phone: connection steps, app and device names. Never your messages, notifications or clipboard. Attach the file to your GitHub issue.")
            }
        }
    }

    private static var version: String {
        Bundle.main.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String ?? "dev"
    }
}

/// The launcher's shortcut: click, then press the new one (Esc cancels).
private struct ShortcutRecorder: View {
    @State private var shortcut = LauncherShortcut.current
    @State private var recording = false
    @State private var monitor: Any?

    var body: some View {
        HStack(spacing: 6) {
            Button(recording ? "Type a shortcut…" : shortcut.title) { recording ? stop() : start() }
                .monospacedDigit()
                .buttonStyle(SecondaryButtonStyle())
            if shortcut != .default && !recording {
                Button { save(.default) } label: { Image(systemName: "arrow.uturn.backward") }
                    .buttonStyle(.borderless)
                    .help("Back to ⌥⌘P")
            }
        }
        .onDisappear(perform: stop)
    }

    private func start() {
        recording = true
        monitor = NSEvent.addLocalMonitorForEvents(matching: .keyDown) { event in
            if event.keyCode == 53 { stop(); return nil } // Esc
            if let new = LauncherShortcut(event) { save(new); stop() } else { NSSound.beep() }
            return nil
        }
    }

    private func stop() {
        recording = false
        if let monitor { NSEvent.removeMonitor(monitor) }
        monitor = nil
    }

    private func save(_ new: LauncherShortcut) {
        shortcut = new
        LauncherShortcut.current = new
    }
}

/// Settings' tabs, in this order on both computers.
enum SettingsTab: String, CaseIterable {
    case general, notifications, sharing, phoneApps, phone, help

    var title: String {
        switch self {
        case .general: "General"
        case .notifications: "Notifications"
        case .sharing: "Sharing"
        case .phoneApps: "Phone apps"
        case .phone: "Phone"
        case .help: "Help"
        }
    }

    var symbol: String {
        switch self {
        case .general: "gearshape"
        case .notifications: "bell"
        case .sharing: "doc.on.clipboard"
        case .phoneApps: "square.grid.2x2"
        case .phone: "iphone"
        case .help: "questionmark.circle"
        }
    }
}
