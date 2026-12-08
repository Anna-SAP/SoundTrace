using SoundTrace.Titles;
using SoundTrace.UI;

namespace SoundTrace.TitleTests;

// Checks the rules that turn window, media and tab titles into short content titles.
// Run with: dotnet run --project tests/Titles -c Release
internal static class Program
{
    private static int _failures, _checks;

    private static readonly string[] Chrome = ["Chrome", "Google Chrome", "chrome"];
    private static readonly string[] Edge = ["Edge", "Microsoft Edge", "msedge"];
    private static readonly string[] Firefox = ["Firefox", "firefox"];
    private static readonly string[] Comet = ["Comet", "comet"];
    private static readonly string[] Spotify = ["Spotify", "Spotify.exe"];
    private static readonly string[] Vlc = ["VLC media player", "VideoLAN", "vlc"];

    private static int Main()
    {
        WindowTitles();
        MediaTitles();
        TabTitles();
        AppIds();
        Rows();
        Playback();
        Console.WriteLine(_failures == 0 ? $"PASS {_checks} checks" : $"FAIL {_failures} of {_checks} checks");
        return _failures == 0 ? 0 : 1;
    }

    private static void WindowTitles()
    {
        Short("(3) Lofi hip hop radio 📚 beats to relax/study to - YouTube - Google Chrome", Chrome,
            "Lofi hip hop radio 📚 beats to relax/study to");
        Short("【4K】某视频标题_哔哩哔哩_bilibili — Mozilla Firefox", Firefox, "【4K】某视频标题");
        Short("YouTube and 2 more pages - Personal - Microsoft\u200B Edge", Edge, "YouTube");
        Short("Never Gonna Give You Up - YouTube - Comet", Comet, "Never Gonna Give You Up");
        Short("庆余年第二季第1集-电视剧-全集-高清正版视频在线观看–爱奇艺 - Google Chrome", Chrome, "庆余年第二季第1集-电视剧");
        Short("Spider-Man: Across the Spider-Verse | Netflix - Google Chrome", Chrome, "Spider-Man: Across the Spider-Verse");
        Short("Video — Mozilla Firefox Private Browsing", Firefox, "Video");
        Short("Artist - Song", Spotify, "Artist - Song");
        Short("song.mp3 - VLC media player", Vlc, "song.mp3");
        Short("Opera Aria.mp3 - VLC media player", Vlc, "Opera Aria.mp3");
        Short("🔊 Podcast episode", [], "Podcast episode");
        Short("▶\uFE0F Song", [], "Song");
        Short("😀 Fun", [], "😀 Fun");
        Short("[12] Team chat", [], "Team chat");
        // Titles that only name the app or an empty page say nothing about the audio.
        Short("Spotify Premium", Spotify, null);
        Short("Spotify", Spotify, null);
        Short("VLC media player", Vlc, null);
        Short("New Tab - Google Chrome", Chrome, null);
        Short("新标签页 - Google Chrome", Chrome, null);
        Short("Mozilla Firefox", Firefox, null);
        Short("Picture-in-Picture", Firefox, null);
        Short(" \u200B ", [], null);
        Short(null, [], null);

        string longTitle = new('长', 100);
        string? cut = TitleText.Shorten(longTitle, []);
        Check(cut is { Length: TitleText.MaxLength } && cut.EndsWith('…'), "long titles are cut to the maximum with an ellipsis");
        var window = TitleText.FromWindow("Video - YouTube - Google Chrome", Chrome);
        Check(window is { Short: "Video", Full: "Video - YouTube - Google Chrome", Origin: TitleOrigin.Window },
            "a window title keeps the full caption for the details");
    }

    private static void MediaTitles()
    {
        Media("Song", "Artist", Spotify, "Song · Artist");
        Media("Video - YouTube", "", Chrome, "Video");
        Media("Video", "www.youtube.com", Chrome, "Video");
        Media("", "Artist", Spotify, "Artist");
        Media("Spotify", "", Spotify, null);
        Media("Song (feat. Artist)", "Artist", Spotify, "Song (feat. Artist)");
        var media = TitleText.FromMedia("Song", "Artist", Spotify);
        Check(media is { Full: "Song — Artist", Origin: TitleOrigin.Media }, "media keeps title and artist in full");
    }

    private static void TabTitles()
    {
        var tab = TitleText.FromTab("(2) Video - YouTube");
        Check(tab is { Short: "Video", Full: "(2) Video - YouTube", Origin: TitleOrigin.Tab }, "a tab title is shortened");
        Check(TitleText.FromTab("New Tab").Short == "New Tab", "an audible tab keeps a placeholder title rather than none");
        Check(TitleText.FromTabs([]) == null, "no audible tabs give no title");
        // A browser's media session names the tab that plays it.
        Check(TitleText.SameContent("Video", "(2) Video - YouTube"), "a media title matches its page title");
        Check(TitleText.SameContent("某视频标题_哔哩哔哩_bilibili", "某视频标题_哔哩哔哩_bilibili"),
            "a page without media metadata publishes its page title");
        Check(!TitleText.SameContent("Video", "Another video - YouTube"), "another tab's title does not match");
        Check(!TitleText.SameContent("", "New Tab"), "empty titles never match");
        Check(TitleText.FromTabs(["A - YouTube"])?.Short == "A", "one tab gives its title");
        Equal(TitleText.FromTabs(["A - YouTube", "B_哔哩哔哩_bilibili"])?.Short, "2 个标签页：A、B", "several tabs are counted and listed");
    }

    private static void AppIds()
    {
        var chrome = App(@"C:\Program Files\Google\Chrome\Application\chrome.exe", Chrome);
        var edge = App(@"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe", Edge);
        var firefox = App(@"C:\Program Files\Mozilla Firefox\firefox.exe", Firefox, "308046B0AF4A39CB");
        var comet = App(@"C:\Users\me\AppData\Local\Perplexity\Comet\Application\comet.exe", Comet);
        var spotify = App(@"C:\Users\me\AppData\Roaming\Spotify\Spotify.exe", Spotify);
        var store = App(@"C:\Program Files\WindowsApps\SpotifyAB\Spotify.exe", Spotify, "SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify");
        var generic = App(@"C:\Tools\App.exe", ["App"]);
        // A Chromium fork that keeps chrome.exe: the worker leaves the ambiguous exe name out of its names.
        var fork = App(@"C:\Users\me\AppData\Local\Perplexity\Comet\Application\chrome.exe", ["Comet"]);

        Check(TitleText.MatchesAppId("Chrome", chrome), "Chrome's ID matches chrome.exe");
        Check(TitleText.MatchesAppId("MSEdge", edge), "Edge's ID matches msedge.exe");
        Check(!TitleText.MatchesAppId("MSEdge", chrome), "Edge's ID does not match Chrome");
        Check(TitleText.MatchesAppId("308046B0AF4A39CB", firefox), "Firefox's hashed ID matches its registered ID");
        Check(TitleText.MatchesAppId("308046B0AF4A39CB;PrivateBrowsingAUMID", firefox), "a private Firefox window matches");
        Check(!TitleText.MatchesAppId("308046B0AF4A39CB", chrome), "Firefox's ID does not match Chrome");
        Check(TitleText.MatchesAppId("Perplexity.Comet", comet), "a vendor-qualified ID matches its executable");
        Check(TitleText.MatchesAppId("Spotify.exe", spotify), "an unregistered app's executable name matches");
        Check(TitleText.MatchesAppId("SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify", store), "a packaged app's ID matches");
        Check(TitleText.MatchesAppId(@"C:\Tools\App.exe", generic), "an executable path matches the image");
        Check(!TitleText.MatchesAppId("Contoso.Notes_1234!App", generic), "generic tokens such as App do not match");
        Check(!TitleText.MatchesAppId("Chrome", fork), "a fork running as chrome.exe does not take Chrome's media");
        Check(TitleText.MatchesAppId("Comet", fork), "a fork running as chrome.exe matches its own brand");

        Check(TitleText.MatchesShellApp(new ShellApp("Firefox", @"C:\Program Files\Mozilla Firefox\firefox.exe"), firefox),
            "a Start menu shortcut's target identifies the app");
        Check(TitleText.MatchesShellApp(new ShellApp("Firefox", null), firefox), "a shortcut name identifies the app");
        Check(!TitleText.MatchesShellApp(new ShellApp("Google Chrome",
            @"{6D809377-6AF0-444B-8957-A3773F02200E}\Google\Chrome\Application\chrome.exe"), firefox),
            "another app's shortcut does not match");
        Check(TitleText.SameAppId("A;Private", "a") && !TitleText.SameAppId(null, "a"), "window IDs compare without suffixes");
    }

    private static void Rows()
    {
        var media = new ContentTitle("Song · Artist", "Song — Artist", TitleOrigin.Media);
        var session = new SourceRow("audio:1", "Spotify", "Speakers · PID 1", "应用", 0.5f, [], media);
        Check(session.Subject == "Song · Artist", "a session row shows the short title beside the app");
        Check(session.ToolTip.Contains("正在播放：Song — Artist"), "the tooltip shows the full title");
        Check(session.ContentNote.Contains("媒体播放信息"), "the note names the media source");
        var tab = new SourceRow("tab:1", "Video", "Chrome · 标签 #1", "标签页", null, [], TitleText.FromTab("Video - YouTube"));
        Check(tab.Subject == null && tab.ContentNote.Length == 0, "a tab row's title is already its content");
        var window = new SourceRow("audio:2", "Comet", "Headphones · PID 2", "浏览器会话", 0.5f, [],
            new ContentTitle("Inbox", "Inbox - Comet", TitleOrigin.Window));
        Check(window.ContentNote.Contains("可能是当前页面"), "a browser window title is marked as approximate");
        var none = new SourceRow("audio:3", "Firefox", "Headphones · PID 3", "浏览器会话", 0.5f, []);
        Check(none.Subject == null && none.ContentNote.Contains("浏览器扩展"), "a browser without a title suggests the extension");
        var pending = none with { TitlePending = true };
        Check(pending.ContentNote.Length == 0 && !pending.ToolTip.Contains("未获取"),
            "a source not yet looked at does not claim that it has no title");
    }

    private static void Playback()
    {
        Check(SourceRow.QuickFor(SourceState.Playing, tab: false, SourceAction.Pause) == SourceAction.Pause,
            "a playing source with media controls gets a pause button");
        Check(SourceRow.QuickFor(SourceState.Playing, tab: false, null) == SourceAction.MuteSession,
            "a source without media controls gets a mute button instead");
        Check(SourceRow.QuickFor(SourceState.Playing, tab: true, null) == SourceAction.MuteTab,
            "a tab without a matching media session mutes the tab");
        Check(SourceRow.QuickFor(SourceState.Paused, tab: false, SourceAction.Play) == SourceAction.Play,
            "a paused source gets a play button");
        Check(SourceRow.QuickFor(SourceState.Muted, tab: false, SourceAction.Pause) == SourceAction.UnmuteSession,
            "a muted session's button unmutes before anything else");
        Check(SourceRow.QuickFor(SourceState.Muted, tab: true, SourceAction.Play) == SourceAction.UnmuteTab,
            "a muted tab's button unmutes it");

        var media = new ContentTitle("Song · Artist", "Song — Artist", TitleOrigin.Media);
        var paused = new SourceRow("audio:1", "Spotify", "Speakers · PID 1", "应用", null,
            [SourceAction.Play, SourceAction.MuteSession], media, State: SourceState.Paused, Quick: SourceAction.Play);
        Check(paused.StatusCaption.StartsWith("已暂停", StringComparison.Ordinal), "a paused row says so before its caption");
        Check(paused.ToolTip.Contains("已暂停：Song — Artist") && !paused.ToolTip.Contains("正在播放"),
            "a paused row's tooltip does not claim that it plays");
        Check(paused.AccessibleText.Contains("已暂停"), "screen readers hear that a row is paused");
        Check(paused.QuickLabel == "播放" && paused.QuickHint == "继续播放", "the play button is named");
        var muted = paused with { State = SourceState.Muted, Quick = SourceAction.UnmuteSession };
        Check(muted.StatusText == "已静音" && muted.QuickLabel == "取消静音", "a muted row offers to unmute");
        var silent = paused with { State = SourceState.Playing, Quick = SourceAction.MuteSession };
        Check(silent.StatusText == null && silent.QuickHint!.Contains("没有"), "a mute fallback explains why there is no pause");
    }

    private static AppIdentity App(string path, string[] names, params string[] ids) =>
        new(path, path[(path.LastIndexOf('\\') + 1)..^4], names, ids);

    private static void Short(string? raw, string[] names, string? expected) =>
        Equal(TitleText.Shorten(raw, names), expected, $"shorten \"{raw}\"");

    private static void Media(string title, string artist, string[] names, string? expected) =>
        Equal(TitleText.FromMedia(title, artist, names)?.Short, expected, $"media \"{title}\" / \"{artist}\"");

    private static void Equal(string? actual, string? expected, string name) =>
        Check(actual == expected, $"{name}: expected {Show(expected)}, got {Show(actual)}");

    private static string Show(string? text) => text == null ? "null" : $"\"{text}\"";

    private static void Check(bool ok, string name)
    {
        _checks++;
        if (ok) return;
        _failures++;
        Console.WriteLine("FAIL " + name);
    }
}
