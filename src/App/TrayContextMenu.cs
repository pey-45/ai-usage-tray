namespace UsageTray;

internal sealed class TrayContextMenu : ContextMenuStrip
{
    private const int ToolWindow = 0x80;

    protected override CreateParams CreateParams
    {
        get
        {
            var parameters = base.CreateParams;
            // Keep the popup menu out of the taskbar and Alt+Tab even when owned by a tool window on Shell_TrayWnd.
            parameters.ExStyle |= ToolWindow;
            return parameters;
        }
    }
}
