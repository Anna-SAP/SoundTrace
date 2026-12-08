using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using SoundTrace.UI;

namespace SoundTrace.Titles;

/// <summary>What is known about the executable that owns an audio session.</summary>
/// <param name="ImagePath">Full path of the app's root process image.</param>
/// <param name="ExeName">Image file name without extension.</param>
/// <param name="Names">Brand, file description, product name and, unless it is ambiguous, the executable name.</param>
/// <param name="AppIds">Exact AppUserModelIDs that Windows or the app registered for it.</param>
internal sealed record AppIdentity(string ImagePath, string ExeName, IReadOnlyList<string> Names, IReadOnlyList<string> AppIds);

/// <summary>An app as the shell's Apps folder resolves an AppUserModelID.</summary>
internal sealed record ShellApp(string? DisplayName, string? TargetPath);

/// <summary>
/// Turns window, media and tab titles into one short title that says what a source plays.
/// Pure text logic; the Windows readers live in <see cref="TitleWorker"/>.
/// </summary>
internal static class TitleText
{
    internal const int MaxLength = 80;

    // Browsers append their own name to the window title. Apps add theirs via AppIdentity.Names.
    private static readonly string[] BrowserNames =
    [
        "Google Chrome", "Chromium", "Microsoft Edge", "Mozilla Firefox", "Firefox", "Firefox Developer Edition",
        "Firefox Nightly", "Mozilla Firefox Private Browsing", "Firefox Private Browsing", "Private Browsing",
        "Perplexity Comet", "Comet", "Brave", "Vivaldi", "Opera", "Opera GX"
    ];

    // Sites that append their name to every page title. Compared in Key() form.
    private static readonly string[] Sites =
    [
        "youtube", "youtubemusic", "bilibili", "哔哩哔哩", "netflix", "twitch", "spotify", "soundcloud",
        "applemusic", "applepodcasts", "primevideo", "disney+", "hulu", "vimeo", "dailymotion", "deezer", "tidal",
        "crunchyroll", "tiktok", "douyin", "抖音", "西瓜视频", "快手", "腾讯视频", "爱奇艺", "iqiyi", "优酷", "youku",
        "芒果tv", "咪咕视频", "搜狐视频", "网易云音乐", "qq音乐", "酷狗音乐", "酷我音乐", "喜马拉雅", "小宇宙",
        "斗鱼", "虎牙", "acfun", "niconico", "ニコニコ動画"
    ];

    // Search-engine filler that video sites put between the content and their name.
    private static readonly string[] SiteFiller =
        ["在线观看", "在线播放", "高清", "正版", "免费", "全集", "官网", "官方网站"];

    // Titles that say nothing about the audio.
    private static readonly HashSet<string> Placeholders = new(StringComparer.Ordinal)
    {
        "newtab", "新标签页", "新建标签页", "新分页", "untitled", "无标题", "about:blank",
        "pictureinpicture", "picture-in-picture", "画中画", "loading", "loading…", "loading...", "正在加载", "正在加载…"
    };

    // Tokens too generic to identify an app inside an AppUserModelID.
    private static readonly HashSet<string> GenericTokens = new(StringComparer.Ordinal)
    {
        "app", "application", "microsoft", "windows", "player", "media", "music", "video", "client", "desktop",
        "main", "host", "service", "browser", "launcher", "helper", "update", "exe"
    };

    // "(3) Inbox" and "[12] Chat" show unread counts, not content.
    private static readonly Regex Counter = new(@"^\s*[\(\[（]\s*\d+\+?\s*[\)\]）]\s*", RegexOptions.CultureInvariant);
    // Some pages prefix a play or speaker symbol. Emoji are listed whole to keep surrogate pairs intact.
    private static readonly Regex Indicator = new(@"^(?:[\s▶►⏵⏯⏸♪♫●•]️?|🔊|🔉|🔈|🎵|🎶)+", RegexOptions.CultureInvariant);
    // Splits "head<separator>tail" at the last separator. A tail never contains a separator character.
    private static readonly Regex Tail = new(
        @"^(?<head>.*\S)(?:\s+[-–—|·•｜:]\s+|\s*[_｜|–—]\s*|-)(?<tail>[^-–—|·•｜_]+)$", RegexOptions.CultureInvariant);
    // Chromium profile names between the page title and the browser name.
    private static readonly Regex Profile = new(
        @"^(?:personal|work|default|guest|profile\s*\d+|个人|工作|默认|访客|来宾|配置文件\s*\d*|用户\s*\d+|\[?inprivate\]?)$",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
    // Edge names extra tabs in its window title: "Page and 3 more pages".
    private static readonly Regex MorePages = new(
        @"\s*(?:and\s+\d+\s+more\s+pages?|和另外\s*\d+\s*个页面|和其他\s*\d+\s*个页面)$",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
    private static readonly Regex HostName = new(@"^[\w-]+(?:\.[\w-]+)+$", RegexOptions.CultureInvariant);

    /// <summary>A tab title reported by the browser extension. Never null: the tab exists.</summary>
    internal static ContentTitle FromTab(string title)
    {
        string full = Normalize(title);
        return new ContentTitle(Shorten(full, []) ?? Truncate(full.Length > 0 ? full : "未命名标签页"), full, TitleOrigin.Tab);
    }

    /// <summary>Summarizes the audible tabs of the browser that owns an audio session.</summary>
    internal static ContentTitle? FromTabs(IReadOnlyList<string> titles)
    {
        if (titles.Count == 0) return null;
        var tabs = titles.Select(FromTab).ToList();
        if (tabs.Count == 1) return tabs[0];
        string list = string.Join("、", tabs.Select(t => t.Short).Distinct(StringComparer.Ordinal));
        return new ContentTitle(Truncate($"{tabs.Count} 个标签页：{list}"),
            string.Join("、", tabs.Select(t => t.Full)), TitleOrigin.Tab);
    }

    /// <summary>Metadata that an app published to the Windows media controls.</summary>
    internal static ContentTitle? FromMedia(string? title, string? artist, IReadOnlyList<string> appNames)
    {
        string? name = Shorten(title, appNames);
        string by = Normalize(artist);
        // Skip an artist that repeats the title or the app, or that is only a site address.
        if (by.Length == 0 || HostName.IsMatch(by) || IsAppName(by, appNames) ||
            name != null && Key(name).Contains(Key(by), StringComparison.Ordinal))
            by = "";
        if (name == null && by.Length == 0) return null;
        string text = name == null ? Truncate(by) : by.Length == 0 ? name : Truncate($"{name} · {by}");
        string full = string.Join(" — ", new[] { Normalize(title), Normalize(artist) }.Where(s => s.Length > 0));
        return new ContentTitle(text, full.Length > 0 ? full : text, TitleOrigin.Media);
    }

    /// <summary>The caption of one of the app's top-level windows.</summary>
    internal static ContentTitle? FromWindow(string? title, IReadOnlyList<string> appNames) =>
        Shorten(title, appNames) is { } text ? new ContentTitle(text, Normalize(title), TitleOrigin.Window) : null;

    /// <summary>
    /// Removes unread counters, play symbols, and trailing app, profile and site names.
    /// Returns null when nothing remains that describes the content.
    /// </summary>
    internal static string? Shorten(string? raw, IReadOnlyList<string> appNames)
    {
        string text = Normalize(raw);
        for (string previous = ""; previous != text;)
        {
            previous = text;
            text = Indicator.Replace(Counter.Replace(text, ""), "").Trim();
        }

        var names = new HashSet<string>(BrowserNames.Concat(appNames).Select(Key).Where(k => k.Length > 0), StringComparer.Ordinal);
        bool afterApp = false, afterSite = false;
        while (Tail.Match(text) is { Success: true } match)
        {
            string tail = match.Groups["tail"].Value.Trim();
            string key = Key(tail);
            bool strip;
            if (names.Contains(key)) strip = afterApp = true;
            else if (afterApp && Profile.IsMatch(tail)) strip = true;
            else if (IsSite(key)) strip = afterSite = true;
            else strip = afterSite && SiteFiller.Any(f => key.Contains(f, StringComparison.Ordinal));
            if (!strip) break;
            text = match.Groups["head"].Value;
        }
        text = MorePages.Replace(text, "").Trim().Trim('-', '–', '—', '|', '｜', '_', '·', '•', ':', ' ');
        if (text.Length == 0 || Placeholders.Contains(Key(text)) || names.Contains(Key(text)) || IsAppName(text, appNames))
            return null;
        return Truncate(text);
    }

    /// <summary>
    /// Whether a browser's media session plays what a tab shows. Browsers publish the page title
    /// when a page sets no media metadata, and sites put the media's title first in the page title.
    /// </summary>
    internal static bool SameContent(string? mediaTitle, string? tabTitle)
    {
        string? media = Shorten(mediaTitle, []), tab = Shorten(tabTitle, []);
        return media != null && tab != null && Key(media) == Key(tab);
    }

    /// <summary>Whether a media session's AppUserModelID belongs to the app.</summary>
    internal static bool MatchesAppId(string appId, AppIdentity app)
    {
        string id = BaseAppId(appId);
        if (id.Length == 0) return false;
        if (app.AppIds.Any(known => string.Equals(BaseAppId(known), id, StringComparison.OrdinalIgnoreCase)))
            return true;
        int slash = id.LastIndexOfAny(['\\', '/']);
        if (slash >= 0)
        {
            // An app without a registered ID can be identified by its executable path.
            if (string.Equals(id, app.ImagePath, StringComparison.OrdinalIgnoreCase)) return true;
            id = id[(slash + 1)..];
        }
        if (id.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) id = id[..^4];

        var candidates = app.Names.Select(Key)
            .Where(k => k.Length >= 3 && !GenericTokens.Contains(k)).ToHashSet(StringComparer.Ordinal);
        return candidates.Contains(Key(id)) ||
            id.Split(['.', '!', '_', ' ', '-'], StringSplitOptions.RemoveEmptyEntries).Any(t => candidates.Contains(Key(t)));
    }

    /// <summary>Whether the shell resolved a media session's ID to this app.</summary>
    internal static bool MatchesShellApp(ShellApp shell, AppIdentity app)
    {
        if (!string.IsNullOrWhiteSpace(shell.TargetPath))
        {
            if (string.Equals(shell.TargetPath, app.ImagePath, StringComparison.OrdinalIgnoreCase)) return true;
            string target = shell.TargetPath[(shell.TargetPath.LastIndexOfAny(['\\', '/']) + 1)..];
            if (target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(target[..^4], app.ExeName, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        string name = Key(shell.DisplayName);
        return name.Length >= 3 && app.Names.Any(n => Key(n) == name);
    }

    internal static bool SameAppId(string? first, string? second) =>
        first != null && second != null && BaseAppId(first).Length > 0 &&
        string.Equals(BaseAppId(first), BaseAppId(second), StringComparison.OrdinalIgnoreCase);

    // Firefox appends ";PrivateBrowsingAUMID" for private windows.
    private static string BaseAppId(string id) => id.Split(';')[0].Trim();

    private static bool IsSite(string key) =>
        Sites.Any(site => key == site || key.Length <= site.Length + 12 && key.Contains(site, StringComparison.Ordinal));

    // "Spotify", "Spotify Premium" and "VLC media player" name the app, not what it plays.
    private static bool IsAppName(string text, IReadOnlyList<string> appNames)
    {
        string key = Key(text);
        foreach (string name in appNames)
        {
            string clean = Normalize(name);
            if (clean.Length < 3) continue;
            if (Key(clean) == key) return true;
            if (text.StartsWith(clean, StringComparison.OrdinalIgnoreCase))
            {
                string rest = text[clean.Length..].Trim();
                if (rest.Length is > 0 and <= 12 && !rest.Contains(' ')) return true;
            }
        }
        return false;
    }

    /// <summary>Removes control and zero-width characters and collapses whitespace.</summary>
    internal static string Normalize(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var builder = new StringBuilder(text.Length);
        bool space = false;
        foreach (char ch in text)
        {
            if (ch is '​' or '‌' or '‍' or '⁠' or '﻿') continue;
            if (char.IsWhiteSpace(ch) || char.IsControl(ch))
            {
                space = builder.Length > 0;
                continue;
            }
            if (space) builder.Append(' ');
            space = false;
            builder.Append(ch);
        }
        return builder.ToString();
    }

    private static string Key(string? text) =>
        Normalize(text).Replace(" ", "", StringComparison.Ordinal).ToLowerInvariant();

    /// <summary>Shortens to <see cref="MaxLength"/> user-perceived characters.</summary>
    internal static string Truncate(string text)
    {
        var info = new StringInfo(text);
        return info.LengthInTextElements <= MaxLength ? text : info.SubstringByTextElements(0, MaxLength - 1).TrimEnd() + "…";
    }
}
