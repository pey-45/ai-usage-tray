using Microsoft.Toolkit.Uwp.Notifications;

namespace UsageTray;

// Muestra los avisos como notificaciones nativas de Windows.
internal static class UsageNotifier
{
    private const string Tag = "usage-alert";
    private const string Group = "usage";

    public static void Show(IReadOnlyList<UsageAlertNotice> notices)
    {
        var (title, body) = UsageAlertText.Build(notices);
        try
        {
            new ToastContentBuilder()
                .AddArgument("action", "open")
                .AddText(title, hintMaxLines: 1)
                .AddText(body)
                .Show(toast =>
                {
                    // Sustituye el aviso anterior en lugar de acumular varios.
                    toast.Tag = Tag;
                    toast.Group = Group;
                    toast.ExpirationTime = DateTimeOffset.Now.AddDays(1);
                });
        }
        catch (Exception error) when (error is System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
        {
            // Las notificaciones pueden estar desactivadas o no disponibles; el widget sigue mostrando el uso.
        }
    }

    // Se invoca en un hilo en segundo plano cuando el usuario hace clic en la notificación.
    public static void OnActivated(Action open) =>
        ToastNotificationManagerCompat.OnActivated += args =>
        {
            if (ToastArguments.Parse(args.Argument).TryGetValue("action", out var action) && action == "open")
                open();
        };

    // Elimina el registro de notificaciones (acceso directo de activación e icono) al desinstalar.
    public static void Unregister()
    {
        try { ToastNotificationManagerCompat.Uninstall(); }
        catch (Exception) { }
    }
}
