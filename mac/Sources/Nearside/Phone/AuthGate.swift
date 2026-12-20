import AppKit
import LocalAuthentication
import Observation
import SwiftUI

/// Touch ID (or the Mac's password) before the phone's things show here: its apps, texts, calls
/// and contacts, photos and files. They all work while the phone is locked, so the Mac has to be
/// the lock: by default once after each wake or unlock of the Mac. One unlock covers them all.
@MainActor @Observable
final class AuthGate {
    static let shared = AuthGate()

    enum Mode: String, CaseIterable, Comparable {
        case never
        case afterWake
        case everyOpen

        static func < (a: Mode, b: Mode) -> Bool { allCases.firstIndex(of: a)! < allCases.firstIndex(of: b)! }

        var title: String {
            switch self {
            case .never: "Never"
            case .afterWake: "After the Mac wakes or unlocks"
            case .everyOpen: "Every time a window opens"
            }
        }
    }

    static let modeKey = "PhoneApps.authentication"

    static var mode: Mode {
        Mode(rawValue: UserDefaults.standard.string(forKey: modeKey) ?? "") ?? .afterWake
    }

    private(set) var unlocked = false
    /// Called when the Mac sleeps or locks (open windows cover themselves).
    @ObservationIgnored var onLock: () -> Void = {}
    @ObservationIgnored private var asking: Task<Bool, Never>?

    private init() {
        let workspace = NSWorkspace.shared.notificationCenter
        for name in [NSWorkspace.screensDidSleepNotification, NSWorkspace.willSleepNotification,
                     NSWorkspace.sessionDidResignActiveNotification] {
            workspace.addObserver(forName: name, object: nil, queue: .main) { [weak self] _ in
                MainActor.assumeIsolated { self?.lock() }
            }
        }
        DistributedNotificationCenter.default().addObserver(forName: .init("com.apple.screenIsLocked"), object: nil, queue: .main) { [weak self] _ in
            MainActor.assumeIsolated { self?.lock() }
        }
    }

    /// Whether a window covered by the lock needs unlocking before it shows again.
    var isLocked: Bool { Self.mode != .never && !unlocked }

    private func lock() {
        unlocked = false
        // Cover open windows whatever the last state was (the setting may have been raised since).
        if Self.mode != .never { onLock() }
    }

    /// Asks if needed; true once the person has proven it's them (or nothing is asked).
    /// `opening` is true when a new app window is about to open.
    func authenticate(opening: Bool, reason: String = "show your phone's apps") async -> Bool {
        switch Self.mode {
        case .never: return true
        case .afterWake: if unlocked { return true }
        case .everyOpen: if unlocked, !opening { return true }
        }
        let ok = await ask(reason)
        if ok { unlocked = true }
        return ok
    }

    /// Settings: lowering when Touch ID is asked needs Touch ID.
    func changeMode(to mode: Mode) async -> Bool {
        if mode < Self.mode, !(await confirm("change when Nearside asks for Touch ID")) { return false }
        UserDefaults.standard.set(mode.rawValue, forKey: Self.modeKey)
        return true
    }

    /// Always asks: for turning the protection down in Settings.
    func confirm(_ reason: String) async -> Bool { await ask(reason) }

    private func ask(_ reason: String) async -> Bool {
        if let asking { return await asking.value } // one prompt at a time
        let task = Task { @MainActor in
            let context = LAContext()
            var error: NSError?
            guard context.canEvaluatePolicy(.deviceOwnerAuthentication, error: &error) else {
                NSLog("Nearside: can't ask for authentication (\(error?.localizedDescription ?? "?")); allowing")
                return true
            }
            NSApp.activate()
            do {
                return try await context.evaluatePolicy(.deviceOwnerAuthentication, localizedReason: reason)
            } catch {
                return false
            }
        }
        asking = task
        defer { asking = nil }
        return await task.value
    }
}

/// Covers a window of the phone's things (texts, calls, photos, files) while the Mac is locked
/// for them: nothing shows until Touch ID says it's you.
struct LockCover: ViewModifier {
    let reason: String
    private var gate: AuthGate { .shared }

    func body(content: Content) -> some View {
        content.overlay {
            if gate.isLocked {
                ZStack {
                    Rectangle().fill(.regularMaterial)
                    VStack(spacing: 10) {
                        Text("Locked").font(.system(size: 15, weight: .semibold))
                        Text("Your Mac locked or slept since this was open.")
                            .font(.system(size: 12))
                            .foregroundStyle(.secondary)
                        Button("Show") { Task { _ = await gate.authenticate(opening: false, reason: reason) } }
                            .buttonStyle(AccentButtonStyle())
                    }
                }
                .ignoresSafeArea()
            }
        }
    }
}

extension View {
    /// Hidden behind Touch ID while the Mac is locked for the phone's things (see AuthGate).
    func lockCover(_ reason: String) -> some View { modifier(LockCover(reason: reason)) }
}
