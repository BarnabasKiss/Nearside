namespace Nearside.Engine;

/// Made-up content for screenshots (Nearside.exe --demo).
internal static class Demo
{
    /// "apps" then "appIcons" events for the launcher: sample names, every icon Nearside's logo.
    /// Sample photos for the panel's strip (--demo --photos), for testing dragging them out.
    public static PhotosView Photos()
    {
        var now = DateTimeOffset.Now.ToUnixTimeMilliseconds();
        return new PhotosView { Items = [new(1, "demo-photo-1.png", now - 60_000, true, 512, 512, false), new(2, "demo-photo-2.png", now - 600_000, false, 512, 512, false)] };
    }

    /// A photo "pulled from the phone": the app's logo, copied under the photo's name.
    public static string PhotoFetched(object? fields)
    {
        var command = System.Text.Json.JsonSerializer.SerializeToElement(fields);
        var id = command.GetProperty("id").GetInt64();
        var folder = Path.Combine(Path.GetTempPath(), "nearside-demo", id.ToString());
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, $"demo-photo-{id}.png");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Assets", "Logo.png"), path, overwrite: true);
        return System.Text.Json.JsonSerializer.Serialize(new { e = "photoFetched", id, @for = command.GetProperty("for").GetString(), path });
    }

    /// Test hook (NEARSIDE_TEST_NOTES=n): n made-up notifications, as a phone with many sends them on
    /// connecting. Short, long and unbroken texts, with and without buttons and a reply.
    public static List<PhoneNote> ManyNotes(int count)
    {
        string[] apps = ["Chat", "Mail", "Calendar", "Parcels", "Daily News", "Bank", "Photos", "Weather"];
        string[] texts =
        [
            "See you soon",
            "Running ten minutes late, save me a seat. The train is stuck outside the station and nobody knows for how long.",
            string.Join(" ", Enumerable.Repeat("A long message that keeps going for several lines, as group chats and newsletters do.", 12)),
            "https://example.com/a/very/long/link/without/any/spaces/that/has/to/break/somewhere/" + new string('x', 120),
        ];
        var now = DateTimeOffset.Now.ToUnixTimeMilliseconds();
        return Enumerable.Range(0, count).Select(i =>
        {
            var app = apps[i % apps.Length];
            List<NoteAction> actions = (i % 3) switch
            {
                0 => [new("Reply", true), new("Mark as read", false)],
                1 => [new("Archive", false), new("Delete", false), new("Snooze for one hour", false)],
                _ => [],
            };
            return new PhoneNote($"many{i}", $"com.example.{app.ToLowerInvariant().Replace(' ', '.')}", app,
                $"{app} notification {i + 1}", texts[i % texts.Length], now - i * 60_000L, actions);
        }).ToList();
    }

    public static IEnumerable<(string Name, string Json)> Apps()
    {
        string[] names = ["Calendar", "Camera", "Chrome", "Clock", "Contacts", "Drive", "Files", "Fit", "Gmail", "Keep", "Maps",
            "Messages", "Music", "News", "Phone", "Photos", "Podcasts", "Recorder", "Settings", "Translate", "Wallet", "Weather"];
        var now = DateTimeOffset.Now.ToUnixTimeMilliseconds();
        string[] recent = ["Maps", "Gmail", "Keep", "Photos", "Weather"];
        var apps = names.Select(n => new Dictionary<string, object>
        {
            ["id"] = $"demo.{n.ToLowerInvariant()}/.Main", ["package"] = $"demo.{n.ToLowerInvariant()}", ["activity"] = ".Main", ["label"] = n,
            ["lastUsed"] = Array.IndexOf(recent, n) is var i and >= 0 ? now - i * 60_000 : 0,
        });
        var logo = Path.Combine(AppContext.BaseDirectory, "Assets", "Logo.png");
        yield return ("apps", System.Text.Json.JsonSerializer.Serialize(new { e = "apps", apps }));
        yield return ("appIcons", System.Text.Json.JsonSerializer.Serialize(new
        {
            e = "appIcons",
            icons = names.Where((_, i) => i % 4 != 3).ToDictionary(n => $"demo.{n.ToLowerInvariant()}/.Main", _ => new { path = logo, adaptive = true }),
        }));
    }

    public static Snapshot Snapshot(bool setup)
    {
        if (setup)
        {
            return new Snapshot
            {
                State = "needsSetup",
                QrPayload = "WIFI:T:ADB;S:nearside-demo;P:demo-password;;",
                Settings = new Settings { MirrorNotifications = true, TextMessages = true },
                // As the engine lists them (SetupFeature.all), for the setup choice.
                SetupFeatures =
                [
                    new("Notifications, with replies", true), new("Text messages", true),
                    new("Your phone's clipboard as you copy", false), new("Calling from this PC, with the sound here", false),
                    new("Your phone's apps in windows", false), new("Your phone's Download and Documents", false),
                    new("Your phone as a webcam", false), new("Connecting over USB", false),
                ],
                ClipboardToastHidden = false,
            };
        }
        var now = DateTimeOffset.Now;
        long Ago(double minutes) => now.AddMinutes(-minutes).ToUnixTimeMilliseconds();
        return new Snapshot
        {
            State = "connected",
            PhoneName = "Pixel 9 Pro",
            AppLinked = true,
            PhoneStatus = new PhoneStatus(76, false, true, 3, "5G"),
            History =
            [
                new("1", "Table for four at 19:30, under the name Kim", true, Ago(0.5)),
                new("2", "https://example.com/trail-maps/north-ridge", false, Ago(4)),
                new("3", "Gate B14, boarding from 10:05", true, Ago(38)),
                new("4", "Remember to bring the charger and the blue folder", false, Ago(130)),
                new("5", "+45 12 34 56 78", true, Ago(1500)),
            ],
            Unseen = ["1"],
            NotifyingApps = new() { ["com.example.chat"] = "Chat", ["com.example.calendar"] = "Calendar", ["com.example.delivery"] = "Parcels", ["com.example.news"] = "Daily News" },
            MutedApps = ["com.example.news"],
            Notifications =
            [
                new("n1", "com.example.chat", "Chat", "Kim", "Running ten minutes late, save me a seat!", Ago(2),
                    [new("Reply", true), new("Mark as read", false)]),
                new("n2", "com.example.calendar", "Calendar", "Dentist", "Tomorrow at 09:00", Ago(25), []),
                new("n3", "com.example.delivery", "Parcels", "Your parcel is on its way", "Arriving today between 14:00 and 16:00", Ago(90), []),
            ],
            Transfers = [new("t1", "holiday-photos.zip", true, "inProgress", null, null)],
            ClipboardToastHidden = false,
            Settings = new Settings { MirrorNotifications = true, TextMessages = true, HistoryLimit = 200, LowBatteryAlert = true },
            Calls = new CallsView
            {
                Show = true,
                AudioHere = true,
                Pinned = "c1",
                List = [new PhoneCall { Key = "c1", Package = "com.google.android.dialer", App = "Phone", State = "ongoing", Title = "Kim",
                    Kind = "Phone call", Can = ["hangup"], IsPhone = true, Number = "+45 20 30 40 50", Since = Ago(3.4) }],
            },
            Messages = new MessagesView
            {
                Loaded = true,
                Selected = 1,
                Threads =
                [
                    new(1, "+45 20 30 40 50", "Kim", "Kim", "See you at the station", Ago(2), false, 1),
                    new(2, "+45 60 70 80 90", "Alex", "Alex", "Thanks, got it", Ago(90), true, 0),
                    new(3, "1234", "1234", null, "Your parcel is ready for pickup", Ago(1500), false, 0),
                ],
                Conversation =
                [
                    new(11, "Are we still on for Saturday?", Ago(70), true, false, false, true, false, true),
                    new(12, "Yes! Train at 10:15", Ago(69), false, false, false, true, true, false),
                    new(13, "Perfect", Ago(68), true, false, false, true, false, false),
                    new(14, "I'll bring the map", Ago(67.5), true, false, false, false, true, false),
                    new(15, "See you at the station", Ago(2), false, false, false, true, true, true),
                ],
            },
        };
    }
}
