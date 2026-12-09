using Microsoft.Toolkit.Uwp.Notifications;
using Windows.UI.Notifications;

namespace UsageTray;

// Muestra los avisos como notificaciones nativas de Windows.
internal static class UsageNotifier
{
    private const string Tag = "usage-alert";
    private const string Group = "usage";

    // Costuras de prueba: por defecto hablan con Windows; las pruebas las sustituyen para no mostrar avisos reales.
    internal static Action<string, string> Send = SendToast;
    internal static Action<Action<string>> Subscribe = SubscribeToasts;
    internal static Action Uninstall = ToastNotificationManagerCompat.Uninstall;

    public static void Show(IReadOnlyList<UsageAlertNotice> notices)
    {
        var (title, body) = UsageAlertText.Build(notices);
        try { Send(title, body); }
        catch (Exception error) when (error is System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
        {
            // Las notificaciones pueden estar desactivadas o no disponibles; el widget sigue mostrando el uso.
        }
    }

    // Sustituye el aviso anterior en lugar de acumular varios.
    internal static void Describe(ToastNotification toast)
    {
        toast.Tag = Tag;
        toast.Group = Group;
        toast.ExpirationTime = DateTimeOffset.Now.AddDays(1);
    }

    private static void SendToast(string title, string body) =>
        new ToastContentBuilder().AddArgument("action", "open").AddText(title, hintMaxLines: 1).AddText(body).Show(Describe);

    // Se invoca en un hilo en segundo plano cuando el usuario hace clic en la notificación.
    public static void OnActivated(Action open) =>
        Subscribe(argument =>
        {
            if (ToastArguments.Parse(argument).TryGetValue("action", out var action) && action == "open")
                open();
        });

    private static void SubscribeToasts(Action<string> handler) =>
        ToastNotificationManagerCompat.OnActivated += args => handler(args.Argument);

    // Elimina el registro de notificaciones (acceso directo de activación e icono) al desinstalar.
    public static void Unregister()
    {
        try { Uninstall(); }
        catch (Exception) { }
    }
}
