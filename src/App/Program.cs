namespace UsageTray;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        Run(args, () => new TrayApp(), Application.Run);
    }

    // Atiende los argumentos especiales y, si es la primera instancia, crea y ejecuta la bandeja.
    // Devuelve true si llegó a ejecutarla.
    internal static bool Run(string[] args, Func<ApplicationContext> create, Action<ApplicationContext> run,
        string mutexName = "UsageTray", string? settingsPath = null)
    {
        if (args.Contains("--unregister-notifications"))
        {
            UsageNotifier.Unregister();
            return false;
        }
        if (args.Contains("--demo-alert"))
        {
            Localization.SetLanguage(SettingsStore.LoadLanguageOrDefault(settingsPath));
            var now = DateTimeOffset.Now;
            UsageNotifier.Show([
                new("OpenCode Go", [
                    new UsageAlertDetail(MetricWindow.Weekly, "85%", now.AddDays(3)),
                    new UsageAlertDetail(MetricWindow.Monthly, "82%", now.AddDays(12))
                ])
            ]);
            return false;
        }

        using var instance = new Mutex(false, mutexName, out bool firstInstance);
        if (!firstInstance)
            return false;

        using var tray = create();
        run(tray);
        return true;
    }
}
