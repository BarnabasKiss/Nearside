using System.Text.Json;
using System.Text.Json.Serialization;

namespace Nearside.Engine;

/// What the engine shows, as the bridge sends it (windows/Sources/NearsideBridge/Snapshot.swift).
public sealed record Snapshot
{
    public string State { get; init; } = "needsSetup";
    public bool OverUSB { get; init; }
    /// Plugged in, but another program has the phone's USB connection (it stays on Wi-Fi).
    public bool UsbInUse { get; init; }
    public string PhoneName { get; init; } = "";
    public bool AppLinked { get; init; }
    public bool IsPairing { get; init; }
    public bool ReinstallingPhoneApp { get; init; }
    public string? InUseOn { get; init; }
    /// While looking for the phone: why it can't be reached yet, and what to do.
    public AwayView? Away { get; init; }
    /// Setup failed after pairing: it can carry on from this step without a new code.
    public int? ResumableSetupStep { get; init; }
    /// The phone works with several computers at once (a phone-wide setting); null until it's said.
    public bool? SharedPhone { get; init; }
    /// The other computers connected to the phone now, while it's shared.
    public List<string> OtherComputers { get; init; } = [];
    /// Phone notifications muted: until then (ms since 1970), or until turned back on.
    public long? MutedUntil { get; init; }
    public bool? MutedIndefinitely { get; init; }
    public bool Muted => MutedIndefinitely != null;
    /// Out of reach for a minute or more: its apps leave the Start menu until it's back.
    public bool PhoneAway { get; init; }
    /// The phone's current notifications, newest first (empty while it isn't connected).
    public List<PhoneNote> Notifications { get; init; } = [];
    /// Apps whose notifications this PC never shows (packages), and those that have sent some (package → name).
    public List<string> MutedApps { get; init; } = [];
    public Dictionary<string, string> NotifyingApps { get; init; } = [];
    public string? QrPayload { get; init; }
    /// The simple setup's pairing code (a link to show as a QR code), while it waits.
    public string? DirectPairLink { get; init; }
    /// "wirelessDebugging" (every feature) or "direct" (the simple setup).
    public string ConnectionMode { get; init; } = "wirelessDebugging";
    /// Features this connection can't do (FeatureID raw values): the simple setup's locked ones.
    public List<string> Locked { get; init; } = [];
    /// Paired for the simple setup already: switching to it needs no new code.
    public bool HasDirectPairing { get; init; }
    /// Every feature, and whether the simple setup has it: setup's lists.
    public List<SetupFeatureItem> SetupFeatures { get; init; } = [];
    /// The website's guides, as Settings lists them (the same as on the Mac).
    public List<GuideItem> Guides { get; init; } = [];
    public bool? ClipboardToastHidden { get; init; }
    public PhoneStatus? PhoneStatus { get; init; }
    /// What's playing on the phone, while Now playing is on.
    public NowPlaying? Media { get; init; }
    public PhoneAppProblem? PhoneAppProblem { get; init; }
    public List<Clip> History { get; init; } = [];
    public List<string> Unseen { get; init; } = [];
    public List<Transfer> Transfers { get; init; } = [];
    public List<SetupStep> SetupSteps { get; init; } = [];
    public Settings Settings { get; init; } = new();
    public CallsView Calls { get; init; } = new();
    /// Only while the panel is open (and recent photos are on).
    public PhotosView? Photos { get; init; }
    /// Only while the Photos window is open: how far it got (the photos: Native.LibraryItems).
    public LibraryView? Library { get; init; }
    /// Only while the Files window is open.
    public FilesView? Files { get; init; }
    /// Only while the Messages window is open.
    public MessagesView? Messages { get; init; }
    /// Only while the Calls window is open.
    public PhoneBookView? PhoneBook { get; init; }

    public bool Connected => State == "connected";
    public bool NeedsSetup => State == "needsSetup";

    public static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };
}

public sealed record Clip(string Id, string Text, bool FromPhone, long Date)
{
    public DateTimeOffset When => DateTimeOffset.FromUnixTimeMilliseconds(Date);
}

public sealed record Transfer(string Id, string Name, bool ToPhone, string Status, string? Path, string? Message);

public sealed record SetupStep(int Id, string Title, string Status, string? Message);

/// SyncEngine.ConnectProblem and its advice (NearsideBridge/Snapshot.swift).
public sealed record AwayView(string Problem, bool NeedsSetup, string Title, string Detail, bool Trying);

public sealed record PhoneStatus(int Battery, bool Charging, bool Wifi, int? Signal, string? Network);

public sealed record SetupFeatureItem(string Name, bool Simple);

public sealed record GuideItem(string Title, string Summary, string Url);

/// Position and duration in seconds (duration 0: unknown). The cover's bytes: Native.MediaArt, read
/// again when ArtId changes.
public sealed record NowPlaying
{
    public string Package { get; init; } = "";
    public string App { get; init; } = "";
    public string Title { get; init; } = "";
    public string Artist { get; init; } = "";
    public bool Playing { get; init; }
    public double Position { get; init; }
    public double Duration { get; init; }
    public double Rate { get; init; } = 1;
    public List<string> Can { get; init; } = [];
    public string? ArtId { get; init; }
}

public sealed record Settings
{
    public bool MirrorNotifications { get; init; }
    public bool ClipboardSync { get; init; } = true;
    public bool TextMessages { get; init; }
    public bool RecentPhotos { get; init; }
    public bool ScreenshotsToPC { get; init; }
    public bool ScreenshotsToPhone { get; init; }
    public bool ShowCalls { get; init; }
    public bool EnterSends { get; init; } = true;
    /// Phone-app windows play their sound on this PC (else on the phone): PhoneSound.
    public bool SoundHere { get; init; } = true;
    /// Apps in windows may record from this PC's microphone while they record.
    public bool Microphone { get; init; } = true;
    public bool RingHere { get; init; }
    public int HistoryLimit { get; init; }
    public bool LowBatteryAlert { get; init; }
    public bool MediaControls { get; init; } = true;
    public bool MediaKeys { get; init; } = true;
    public int FrameRate { get; init; } = 60;
    /// Phone apps' picture: "auto", "sharper" or "smoother" (PhoneQuality).
    public string Quality { get; init; } = "auto";
}

public sealed record PhotosView
{
    public bool Denied { get; init; }
    public List<PhonePhoto> Items { get; init; } = [];
}

public sealed record FilesView
{
    public string Folder { get; init; } = "";
    public bool Loading { get; init; }
    public bool Failed { get; init; }
    public List<FolderStep> Trail { get; init; } = [];
    public List<PhoneFile> Entries { get; init; } = [];
}

public sealed record FolderStep(string Name, string Path);

/// Opens: a click opens it in its app (a document, picture, song or video); else it's shown in its folder.
public sealed record PhoneFile(string Name, string Path, bool Folder, long Size, long Modified, bool Opens)
{
    public DateTimeOffset When => DateTimeOffset.FromUnixTimeMilliseconds(Modified);
}

public sealed record LibraryView(bool Loading, bool More, bool Denied, int Count, int Thumbs);

public sealed record PhonePhoto(long Id, string Name, long Date, bool IsScreenshot, int Width, int Height, bool Thumbnail);

public sealed record CallsView
{
    public bool Show { get; init; }
    public bool RingHere { get; init; }
    public bool Muted { get; init; }
    public bool AudioHere { get; init; }
    public List<PhoneCall> List { get; init; } = [];
    public string? Ringing { get; init; }
    public string? Pinned { get; init; }
    /// The number just called from this PC, until the phone shows the call.
    public string? Placing { get; init; }
}

public sealed record PhoneCall
{
    public string Key { get; init; } = "";
    public string Package { get; init; } = "";
    public string App { get; init; } = "";
    public string State { get; init; } = "";
    public string Title { get; init; } = "";
    public string Kind { get; init; } = "";
    public List<string> Can { get; init; } = [];
    public bool IsPhone { get; init; }
    public long? Since { get; init; }
    public string? Number { get; init; }
    public string? Photo { get; init; }
}

/// The Calls window's contacts (starred first) and recent calls.
public sealed record PhoneBookView
{
    public bool ContactsLoaded { get; init; }
    public bool RecentsLoaded { get; init; }
    public bool NeedsNewerPhoneApp { get; init; }
    /// Calling from this PC (Wireless debugging); the simple setup shows the lists only.
    public bool CanCall { get; init; }
    /// The contacts' pictures already here, as "4,9" (their bytes: Native.ContactPhoto).
    public string PhotosReady { get; init; } = "";
    public List<Contact> Contacts { get; init; } = [];
    public List<RecentCall> Recents { get; init; } = [];
    public string? ContactsProblem { get; init; }
    public string? RecentsProblem { get; init; }
}

public sealed record Contact
{
    public string Name { get; init; } = "";
    public bool Starred { get; init; }
    public long? Photo { get; init; }
    public List<ContactNumber> Numbers { get; init; } = [];
}

public sealed record ContactNumber(string Number, string Label);

/// Kind: incoming, outgoing, missed, rejected, blocked or voicemail. Count: calls in a row shown as one.
public sealed record RecentCall(string Number, string? Name, long Date, int Duration, string Kind, int Count, bool Dialable, long? Photo = null)
{
    public DateTimeOffset When => DateTimeOffset.FromUnixTimeMilliseconds(Date);
    public string Title => Name ?? (Number.Length == 0 ? "Unknown caller" : Number);
}

public sealed record MessagesView
{
    public bool Loaded { get; init; }
    public List<MessageThread> Threads { get; init; } = [];
    public string? Problem { get; init; }
    public string? SendError { get; init; }
    public long? Selected { get; init; }
    /// The selected conversation's messages are still on their way from the phone.
    public bool ConversationLoading { get; init; }
    public List<TextMessage> Conversation { get; init; } = [];
}

/// Group: an MMS group conversation of People (you included); replies go from the phone.
public sealed record MessageThread(long Id, string Address, string Title, string? Name, string Snippet, long Date, bool Outgoing, int Unread,
    bool Group = false, int People = 2)
{
    public DateTimeOffset When => DateTimeOffset.FromUnixTimeMilliseconds(Date);
}

/// Images: an MMS's picture part ids as "40,41", Ready those whose preview is here (strings, so
/// messages compare equal when unchanged). Sender: who sent it, in a group.
public sealed record TextMessage(long Id, string Body, long Date, bool Outgoing, bool Failed, bool Pending, bool First, bool Last, bool Header,
    string? Images = null, string? Ready = null, int Other = 0, string? Sender = null)
{
    public DateTimeOffset When => DateTimeOffset.FromUnixTimeMilliseconds(Date);
}

public sealed record PhoneAppProblem(string Kind, string? Message);

public sealed record PhoneNote(string Key, string Package, string App, string Title, string Text, long Posted, List<NoteAction> Actions)
{
    public DateTimeOffset When => DateTimeOffset.FromUnixTimeMilliseconds(Posted);
}

public sealed record NoteAction(string Title, bool Reply);
