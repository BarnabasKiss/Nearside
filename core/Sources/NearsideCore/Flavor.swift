import Foundation

/// Released build or development build ("Nearside Dev"). A development build runs beside the
/// released app: its own phone app (dev.nearside.dev, from a debug APK), helper, sockets, data
/// folder and pairing token, so working on Nearside never touches the copy used day to day. The
/// phone's side is android/app/src/main/java/dev/nearside/Ids.kt; the two must agree.
///
/// On the Mac the app's Info.plist says which (NearsideDev, set by mac/scripts/bundle.sh).
/// Elsewhere the computer app sets `isDev` before the engine starts.
public enum Flavor {
    nonisolated(unsafe) public static var isDev =
        (Bundle.main.object(forInfoDictionaryKey: "NearsideDev") as? Bool) == true

    public static var appName: String { isDev ? "Nearside Dev" : "Nearside" }
    static var phonePackage: String { isDev ? "dev.nearside.dev" : "dev.nearside" }
    static var helperName: String { isDev ? "nearside-helper-dev" : "nearside-helper" }
    static var displaySocket: String { isDev ? "localabstract:nearside-display-dev" : "localabstract:nearside-display" }
}
