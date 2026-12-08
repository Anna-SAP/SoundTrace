namespace SoundTrace.UI;

public enum SourceAction { FocusTab, MuteTab, CloseTab, CloseApp, EndProcess, MuteSession }

public sealed record SourceRow(
    string Id, string Title, string Detail, string KindLabel, float? Peak, IReadOnlyList<SourceAction> Actions)
{
    internal bool IsTab => KindLabel == "标签页";
    internal string Caption => string.IsNullOrWhiteSpace(Detail) ? KindLabel : $"{KindLabel}  ·  {Detail}";
}
