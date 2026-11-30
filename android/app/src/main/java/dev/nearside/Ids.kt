package dev.nearside

/**
 * Names that differ between the released app (dev.nearside) and debug builds ("Nearside Dev",
 * dev.nearside.dev), so both install side by side, each with its own helper and sockets. The
 * computer's side is core/Sources/NearsideCore/Flavor.swift; the two must agree.
 */
object Ids {
    const val PACKAGE = BuildConfig.APPLICATION_ID
    private val suffix = if (PACKAGE.endsWith(".dev")) "-dev" else ""
    val HELPER = "nearside-helper$suffix"
    val DISPLAY = "nearside-display$suffix"

    /** Either build: neither lists itself, or the other, as a phone app. */
    fun isNearside(pkg: String?) = pkg == "dev.nearside" || pkg == "dev.nearside.dev"
}
