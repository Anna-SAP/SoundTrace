namespace SoundTrace.UI;

public enum SourceAction
{
    FocusTab, MuteTab, CloseTab, CloseApp, EndProcess, MuteSession, UnmuteTab, UnmuteSession, Pause, Play
}

/// <summary>Whether a listed source is making sound, or was stopped in a way the user can undo.</summary>
public enum SourceState { Playing, Paused, Muted }

/// <summary>Where a content title came from, in decreasing order of certainty.</summary>
public enum TitleOrigin
{
    /// <summary>A tab the browser extension reports as audible.</summary>
    Tab,
    /// <summary>Metadata the app published to the Windows media controls.</summary>
    Media,
    /// <summary>The caption of the app's foremost window. For a browser, the page in front.</summary>
    Window
}

/// <summary>What a source is playing: a short form for the row and the complete text.</summary>
public sealed record ContentTitle(string Short, string Full, TitleOrigin Origin);

/// <param name="Quick">The action of the button on the row itself. Always one of <paramref name="Actions"/>.</param>
public sealed record SourceRow(
    string Id, string Title, string Detail, string KindLabel, float? Peak, IReadOnlyList<SourceAction> Actions,
    ContentTitle? Content = null, bool TitlePending = false, SourceState State = SourceState.Playing,
    SourceAction? Quick = null)
{
    internal bool IsTab => KindLabel == "标签页";
    internal string Caption => string.IsNullOrWhiteSpace(Detail) ? KindLabel : $"{KindLabel}  ·  {Detail}";

    /// <summary>Shown before the caption of a source that is not making sound.</summary>
    internal string? StatusText => State switch
    {
        SourceState.Paused => "已暂停",
        SourceState.Muted => "已静音",
        _ => null
    };

    internal string StatusCaption => StatusText is { } status ? $"{status}  ·  {Caption}" : Caption;

    /// <summary>Shown beside the app name. A tab row's title is already its content.</summary>
    internal string? Subject => IsTab ? null : Content?.Short;

    internal string AccessibleText => Subject is { } subject ? $"{Title}，{subject}，{StatusCaption}" : $"{Title}，{StatusCaption}";

    /// <summary>The short name of the row button, for example "暂停".</summary>
    internal string? QuickLabel => Quick is { } quick ? QuickName(quick) : null;

    /// <summary>Tooltip of the row button. Says why a source that cannot be paused offers mute instead.</summary>
    internal string? QuickHint => Quick switch
    {
        SourceAction.Pause => "暂停播放",
        SourceAction.Play => "继续播放",
        SourceAction.MuteTab => "静音此标签页（未找到它可暂停的播放控制）",
        SourceAction.MuteSession => "静音此来源（它没有向 Windows 提供可暂停的播放控制）",
        SourceAction.UnmuteTab or SourceAction.UnmuteSession => "取消静音",
        _ => null
    };

    internal static string QuickName(SourceAction action) => action switch
    {
        SourceAction.Pause => "暂停",
        SourceAction.Play => "播放",
        SourceAction.MuteTab or SourceAction.MuteSession => "静音",
        SourceAction.UnmuteTab or SourceAction.UnmuteSession => "取消静音",
        _ => action.ToString()
    };

    /// <summary>
    /// The button on the row: undo a mute first, then play or pause, and mute a source that offers
    /// no playback control, so that every row can be stopped and restored in place.
    /// </summary>
    /// <param name="playback">The Play or Pause action the source offers, if any.</param>
    internal static SourceAction QuickFor(SourceState state, bool tab, SourceAction? playback) =>
        state == SourceState.Muted ? tab ? SourceAction.UnmuteTab : SourceAction.UnmuteSession :
        playback ?? (tab ? SourceAction.MuteTab : SourceAction.MuteSession);

    /// <summary>Explains where the content title came from, or why there is none.</summary>
    internal string ContentNote => IsTab || Content is null && TitlePending ? "" : Content?.Origin switch
    {
        TitleOrigin.Tab => "标题来自浏览器扩展报告的发声标签页。",
        TitleOrigin.Media => "标题来自应用发布给 Windows 的媒体播放信息。",
        TitleOrigin.Window when KindLabel == "浏览器会话" => "标题取自浏览器最前面的窗口，可能是当前页面，而不是发声的标签页。",
        TitleOrigin.Window => "标题取自应用窗口。",
        _ when KindLabel == "浏览器会话" => "未获取到播放内容。启用浏览器扩展可显示发声的标签页。",
        _ when KindLabel == "系统" => "",
        _ => "此来源没有可读取的媒体信息或窗口标题。"
    };

    internal string ToolTip
    {
        get
        {
            var lines = new List<string> { Title };
            if (Content is { } content && content.Full != Title)
                lines.Add(IsTab ? content.Full : content.Origin switch
                {
                    TitleOrigin.Tab => $"发声标签页：{content.Full}",
                    TitleOrigin.Media when State == SourceState.Paused => $"已暂停：{content.Full}",
                    TitleOrigin.Media => $"正在播放：{content.Full}",
                    _ => $"窗口标题：{content.Full}"
                });
            lines.Add(StatusCaption);
            if (ContentNote.Length > 0) lines.Add(ContentNote);
            return string.Join(Environment.NewLine, lines);
        }
    }
}
