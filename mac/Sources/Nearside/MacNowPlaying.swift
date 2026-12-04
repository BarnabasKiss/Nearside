import AppKit
import MediaPlayer
import NearsideCore
import os

/// While the phone plays, the Mac's own media controls are the phone's: Control Center's Now
/// Playing and the keyboard's play and skip keys. Nearside claims them only while the phone
/// plays (and Settings allows it); a minute after it pauses or stops they go back to the Mac's
/// own players.
@MainActor
final class MacNowPlaying {
    private let engine: SyncEngine
    private let center = MPNowPlayingInfoCenter.default()
    private let commands = MPRemoteCommandCenter.shared()
    private var claimed = false
    /// The handlers added when claiming, to remove exactly those.
    private var targets: [(MPRemoteCommand, Any)] = []
    private var release: Timer?
    private var artFor: Data?
    private var artwork: MPMediaItemArtwork?
    private static let log = Logger(subsystem: "dev.nearside.mac", category: "media")

    init(engine: SyncEngine) {
        self.engine = engine
        update()
    }

    private func update() {
        withObservationTracking {
            show(engine.mediaKeys ? engine.media.nowPlaying : nil, art: engine.media.art)
        } onChange: { [weak self] in
            Task { @MainActor in self?.update() }
        }
    }

    private func show(_ now: NowPlaying?, art: Data?) {
        guard let now else { return letGo() }
        if now.playing {
            release?.invalidate()
            release = nil
            if !claimed { claim() }
        } else if !claimed {
            return // paused before it was ever claimed: the Mac's own players keep the keys
        } else if release == nil {
            release = Timer.scheduledTimer(withTimeInterval: 60, repeats: false) { [weak self] _ in
                MainActor.assumeIsolated { self?.letGo() }
            }
        }
        if art != artFor {
            artFor = art
            artwork = art.flatMap(NSImage.init(data:)).map { image in
                MPMediaItemArtwork(boundsSize: image.size) { _ in image }
            }
        }
        var info: [String: Any] = [
            MPMediaItemPropertyTitle: now.title,
            MPMediaItemPropertyArtist: now.artist.isEmpty ? now.app : now.artist,
            MPNowPlayingInfoPropertyElapsedPlaybackTime: now.position(at: Date()),
            MPNowPlayingInfoPropertyPlaybackRate: now.playing ? now.rate : 0,
        ]
        if now.duration > 0 { info[MPMediaItemPropertyPlaybackDuration] = now.duration }
        if let artwork { info[MPMediaItemPropertyArtwork] = artwork }
        center.nowPlayingInfo = info
        center.playbackState = now.playing ? .playing : .paused
        commands.previousTrackCommand.isEnabled = now.can.contains(.prev)
        commands.nextTrackCommand.isEnabled = now.can.contains(.next)
        commands.changePlaybackPositionCommand.isEnabled = now.can.contains(.seek) && now.duration > 0
    }

    private func claim() {
        claimed = true
        Self.log.notice("the phone is playing: the Mac's media controls are its now")
        // Each handler checks again: a key pressed just after the feature was turned off (or the
        // controls let go) must never reach the phone.
        func on(_ command: MPRemoteCommand, _ act: @escaping @MainActor (PhoneMedia, MPRemoteCommandEvent) -> Bool) {
            let token = command.addTarget { [weak self] event in
                // On the main thread (as macOS calls these); else handed to it, answered at once.
                guard Thread.isMainThread else {
                    nonisolated(unsafe) let event = event
                    DispatchQueue.main.async { MainActor.assumeIsolated { _ = self?.handle(event, act) } }
                    return .success
                }
                return MainActor.assumeIsolated { self?.handle(event, act) ?? .noActionableNowPlayingItem }
            }
            targets.append((command, token))
        }
        on(commands.playCommand) { media, _ in media.play(); return true }
        on(commands.pauseCommand) { media, _ in media.pause(); return true }
        on(commands.togglePlayPauseCommand) { media, _ in media.toggle(); return true }
        on(commands.nextTrackCommand) { media, _ in media.next(); return true }
        on(commands.previousTrackCommand) { media, _ in media.previous(); return true }
        on(commands.changePlaybackPositionCommand) { media, event in
            guard let event = event as? MPChangePlaybackPositionCommandEvent else { return false }
            media.seek(to: event.positionTime)
            return true
        }
        for command in [commands.playCommand, commands.pauseCommand, commands.togglePlayPauseCommand] {
            command.isEnabled = true
        }
    }

    private func handle(_ event: MPRemoteCommandEvent,
                        _ act: @MainActor (PhoneMedia, MPRemoteCommandEvent) -> Bool) -> MPRemoteCommandHandlerStatus {
        guard claimed, engine.mediaControls, engine.mediaKeys else { return .noActionableNowPlayingItem }
        return act(engine.media, event) ? .success : .commandFailed
    }

    private func letGo() {
        release?.invalidate()
        release = nil
        guard claimed else { return }
        claimed = false
        Self.log.notice("the Mac's media controls are its own again")
        // Each handler by the token it was added with (a nil target doesn't reliably remove them).
        for (command, token) in targets { command.removeTarget(token) }
        targets = []
        for command in [commands.playCommand, commands.pauseCommand, commands.togglePlayPauseCommand,
                        commands.nextTrackCommand, commands.previousTrackCommand, commands.changePlaybackPositionCommand] {
            command.isEnabled = false
        }
        center.nowPlayingInfo = nil
        center.playbackState = .stopped
    }
}
