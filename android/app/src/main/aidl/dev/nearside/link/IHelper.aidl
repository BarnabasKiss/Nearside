package dev.nearside.link;

import android.app.PendingIntent;
import android.content.Intent;
import android.os.ParcelFileDescriptor;

/** Implemented by the shell-uid helper; called by the Nearside app. */
interface IHelper {
    /** Relays one JSON message to the Mac. False when no Mac is connected or it's rejected. */
    boolean sendToMac(String json);
    boolean isMacConnected();
    /**
     * Fires a notification's PendingIntent as shell, which may start activities from the
     * background (apps can't), so "open" and app-opening buttons work from the Mac.
     */
    boolean sendIntent(in PendingIntent intent, in Intent fillIn);
    /**
     * Sends a shared file to the Mac: the helper copies it to its staging dir and tells the
     * Mac, which pulls it over adb. False when no Mac is connected.
     */
    boolean sendFile(String name, in ParcelFileDescriptor fd);
    /** The same as sendIntent, opening on display [displayId] (a Mac window's). */
    boolean sendIntentOnDisplay(in PendingIntent intent, int displayId);
    /** Whether wireless debugging is on (apps can't read that setting; the shell can). */
    boolean isWirelessDebuggingOn();
    /**
     * The apps in computer windows, as a JSON array of {"package", "display"}, for [guest]: an app
     * the person allowed to see them. Its own screens may then show over a window's app there.
     */
    String computerApps(String guest);
    /** Ends [pkg]'s use of the computer window on [displayId]: it goes back to the phone, behind. */
    boolean closeComputerApp(int displayId, String pkg);
    /** The connected computers, as a JSON array of {"id", "name"} (several while the phone is shared). */
    String computers();
    /** As sendFile, to computer [to] (an id from computers()); empty: to every one connected. */
    boolean sendFileTo(String name, in ParcelFileDescriptor fd, String to);
}
