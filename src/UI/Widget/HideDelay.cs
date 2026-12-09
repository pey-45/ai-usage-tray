namespace UsageTray;

internal sealed class HideDelay
{
    // Confirmación antes de ocultar por pantalla completa o barra autooculta.
    private const int HideDelayMilliseconds = 500;
    private long? _taskbarHiddenSince;
    private long? _fullscreenSince;
    private nint _fullscreenWindow;

    public bool ShouldHide(bool taskbarHidden, nint fullscreenWindow, long now)
    {
        if (!taskbarHidden) _taskbarHiddenSince = null;
        else _taskbarHiddenSince ??= now;
        if (fullscreenWindow == 0 || fullscreenWindow != _fullscreenWindow) _fullscreenSince = null;
        if (fullscreenWindow != 0) _fullscreenSince ??= now;
        _fullscreenWindow = fullscreenWindow;
        return (_taskbarHiddenSince is { } taskbarSince && now - taskbarSince >= HideDelayMilliseconds)
            || (_fullscreenSince is { } fullscreenSince && now - fullscreenSince >= HideDelayMilliseconds);
    }
}
