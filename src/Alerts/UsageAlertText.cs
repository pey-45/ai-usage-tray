namespace UsageTray;

internal static class UsageAlertText
{
    // Una notificación de Windows muestra el título y unas pocas líneas de texto.
    public static (string Title, string Body) Build(IReadOnlyList<UsageAlertNotice> notices,
        DateTimeOffset? now = null)
    {
        if (notices.Count == 1)
            return (Texts.AlertsSingleTitle(notices[0].ProviderName),
                string.Join("\n", DetailLines(notices[0].Details, now)));
        return (Texts.AlertsSeveralTitle, string.Join("\n", notices.SelectMany(notice =>
            DetailLines(notice.Details, now).Select(detail => $"{notice.ProviderName} · {detail}"))));
    }

    private static IEnumerable<string> DetailLines(IReadOnlyList<UsageAlertDetail> details, DateTimeOffset? now) =>
        details.Select(detail => detail.ResetAt is { } reset
            ? $"{Texts.Window(detail.Window)} {detail.PercentText} · {Texts.FormatReset(reset, now)}"
            : $"{Texts.Window(detail.Window)} {detail.PercentText}");
}
