namespace SoundTrace.UI;

public enum SourceAction { FocusTab, MuteTab, CloseTab, CloseApp, EndProcess, MuteSession }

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

public sealed record SourceRow(
    string Id, string Title, string Detail, string KindLabel, float? Peak, IReadOnlyList<SourceAction> Actions,
    ContentTitle? Content = null, bool TitlePending = false)
{
    internal bool IsTab => KindLabel == "标签页";
    internal string Caption => string.IsNullOrWhiteSpace(Detail) ? KindLabel : $"{KindLabel}  ·  {Detail}";

    /// <summary>Shown beside the app name. A tab row's title is already its content.</summary>
    internal string? Subject => IsTab ? null : Content?.Short;

    internal string AccessibleText => Subject is { } subject ? $"{Title}，{subject}，{Caption}" : $"{Title}，{Caption}";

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
                    TitleOrigin.Media => $"正在播放：{content.Full}",
                    _ => $"窗口标题：{content.Full}"
                });
            lines.Add(Caption);
            if (ContentNote.Length > 0) lines.Add(ContentNote);
            return string.Join(Environment.NewLine, lines);
        }
    }
}
