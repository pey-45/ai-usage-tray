namespace UsageTray;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        if (args.Contains("--unregister-notifications"))
        {
            UsageNotifier.Unregister();
            return;
        }
        if (args.Contains("--demo-alert"))
        {
            Localization.SetLanguage(SettingsStore.LoadLanguageOrDefault());
            var now = DateTimeOffset.Now;
            UsageNotifier.Show([
                new("OpenCode Go", [
                    new UsageAlertDetail(MetricWindow.Weekly, "85%", now.AddDays(3)),
                    new UsageAlertDetail(MetricWindow.Monthly, "82%", now.AddDays(12))
                ])
            ]);
            return;
        }

        using var instance = new Mutex(false, "UsageTray", out bool firstInstance);
        if (!firstInstance)
            return;

        using var tray = new TrayApp();
        Application.Run(tray);
    }
}
