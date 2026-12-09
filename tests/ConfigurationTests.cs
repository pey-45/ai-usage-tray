using System.ComponentModel;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security;
using System.Windows.Forms;
using UsageTray;

// Pruebas de la ventana de configuración y del editor de avisos, sin tocar datos ni proveedores reales.
internal static class ConfigurationTests
{
    private const uint WmClose = 0x0010;

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "FindWindowW")]
    private static extern nint FindWindow(string className, string? title);

    [DllImport("user32.dll", EntryPoint = "PostMessageW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessage(nint handle, uint message, nint wParam, nint lParam);

    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }

    private static IEnumerable<Control> Descendants(Control parent) => parent.Controls.Cast<Control>()
        .SelectMany(control => new[] { control }.Concat(Descendants(control)));

    private static void Pump(Func<bool> done)
    {
        var timer = System.Diagnostics.Stopwatch.StartNew();
        while (!done() && timer.Elapsed < TimeSpan.FromSeconds(5))
        {
            Application.DoEvents();
            Thread.Sleep(2);
        }
        Check(done(), "Timed out waiting for the form");
    }

    private static ProviderState[] States(params (string Id, bool Enabled, bool Alerts)[] preferences) =>
        [.. preferences.Select(p => new ProviderState(
            ProviderSources.All.Single(d => d.Id == p.Id) , new() { Id = p.Id, Enabled = p.Enabled, AlertsEnabled = p.Alerts }))];

    private static ProviderState[] DefaultStates() => States(("claude", true, true), ("codex", false, true),
        ("gemini", true, false), ("opencode", true, true));

    private static ConfigurationForm Open(IReadOnlyList<ProviderState> states, bool? dark, WidgetLayout layout,
        bool startup, Action<TrayPreferences, bool> save, IReadOnlyList<AlertRule>? rules = null,
        AppLanguage? language = null, Func<ProviderDefinition, Task<ProviderReading>>? read = null)
    {
        var form = new ConfigurationForm(states, dark, layout, startup, save, rules, language
#if DEBUG
            , null
#endif
            , read) { Opacity = 0, ShowInTaskbar = false };
        form.Show();
        Application.DoEvents();
        return form;
    }

    private static T Find<T>(Control root, Func<T, bool> where) where T : Control =>
        Descendants(root).OfType<T>().Single(where);

    private static ComboBox Combo(Control root, string accessibleName) =>
        Find<ComboBox>(root, combo => combo.AccessibleName == accessibleName);

    private static Button Press(Control root, string text) => Find<Button>(root, button => button.Text == text);

    private static void ClickCheck(LinkLabel link) =>
        typeof(LinkLabel).GetMethod("OnLinkClicked", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(link, [new LinkLabelLinkClickedEventArgs(new LinkLabel.Link())]);

    private static ProviderReading Connected() =>
        new([new(MetricWindow.Session, 10, DateTimeOffset.Now.AddHours(1))]);

    private static void Select(ListView list, int index)
    {
        list.Items[index].Selected = true;
        Application.DoEvents();
    }

    // Cierra el MessageBox de error de guardado desde dentro de su bucle modal.
    private static void CloseMessageBoxWhenShown(string caption)
    {
        var timer = new System.Windows.Forms.Timer { Interval = 10 };
        timer.Tick += (_, _) =>
        {
            nint handle = FindWindow("#32770", caption);
            if (handle == 0) return;
            timer.Stop();
            timer.Dispose();
            PostMessage(handle, WmClose, 0, 0);
        };
        timer.Start();
    }

    public static void Run()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            var originalLanguage = Localization.Language;
            try
            {
                Localization.SetLanguage(AppLanguage.Spanish);
                FormAndOrdering();
                AlertEditing();
                ConnectionChecks();
                SavingAndCancelling();
                Edges();
            }
            catch (Exception error) { failure = error; }
            finally { Localization.SetLanguage(originalLanguage); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null) throw new Exception("Configuration tests failed: " + failure.Message, failure);
        Console.WriteLine("OK: configuration form, ordering, alert editor, connection check, saving and cancelling.");
    }

    private static void FormAndOrdering()
    {
        var states = DefaultStates();
        var rules = new List<AlertRule>
        {
            new("claude", MetricWindow.Session, true, 80), new("claude", MetricWindow.Weekly, false, 70),
            new("gemini", MetricWindow.Session, true, 50)
        };
        TrayPreferences? saved = null;
        bool? savedStartup = null;
        using var form = Open(states, true, WidgetLayout.TwoRows, true, (p, s) => { saved = p; savedStartup = s; }, rules,
            AppLanguage.Spanish);
        var list = Find<ListView>(form, _ => true);
        Check(Combo(form, Texts.Theme).SelectedIndex == 2 && Combo(form, Texts.WidgetLayout).SelectedIndex == 1
            && Combo(form, Texts.Language).SelectedIndex == 0, "Dark theme, two rows and Spanish must be preselected");
        Check(Find<CheckBox>(form, box => box.Text == Texts.StartWithWindows).Checked, "Startup box must start checked");
        Check(list.Items.Cast<ListViewItem>().Select(item => item.Checked).SequenceEqual([true, false, true, true]),
            "Enabled providers must be checked");
        string tag = Texts.WindowTag(MetricWindow.Session);
        Check(list.Items[0].SubItems[2].Text == $"{tag} 80%", "Only enabled limits must be summarized");
        Check(list.Items[1].SubItems[2].Text == Texts.DisabledSummary, "A provider without enabled limits shows a dash");
        Check(list.Items[2].SubItems[2].Text == Texts.DisabledSummary, "A provider with alerts off shows a dash");
        Check(list.SelectedIndices.Count == 1 && list.SelectedIndices[0] == 0, "The first provider must be selected");
        var editor = Find<AlertLimitsEditor>(form, _ => true);
        Check(editor.Visible && editor.Text == Texts.AlertsFor("Claude"), "The editor must show the selected provider");
        var link = Find<LinkLabel>(form, _ => true);
        Check(link.Enabled, "The connection check must be enabled with a selection");

        Press(form, Texts.MoveUp).PerformClick();
        Application.DoEvents();
        Check(list.Items[0].Text == "Claude", "Moving the first provider up must do nothing");
        Press(form, Texts.MoveDown).PerformClick();
        Application.DoEvents();
        Check(list.Items.Cast<ListViewItem>().Select(item => item.Text).SequenceEqual(
                ["Codex", "Claude", "Antigravity", "OpenCode Go"]) && list.SelectedIndices[0] == 1,
            "Moving down must swap and keep the selection");
        Select(list, 3);
        Press(form, Texts.MoveDown).PerformClick();
        Application.DoEvents();
        Check(list.Items[3].Text == "OpenCode Go", "Moving the last provider down must do nothing");
        Press(form, Texts.MoveUp).PerformClick();
        Application.DoEvents();
        Check(list.Items[2].Text == "OpenCode Go" && list.Items[3].Text == "Antigravity", "Moving up must swap");

        list.SelectedItems[0].Selected = false;
        Application.DoEvents();
        Check(!editor.Visible && !link.Enabled, "Without a selection the editor is hidden and the check disabled");
        Press(form, Texts.MoveDown).PerformClick();
        Check(list.Items[2].Text == "OpenCode Go", "Moving without a selection must do nothing");

        list.Items[0].Checked = false;
        Press(form, Texts.Save).PerformClick();
        Check(saved is not null && savedStartup == true && saved.DarkMode == true
            && saved.Layout == WidgetLayout.TwoRows && saved.Language == AppLanguage.Spanish,
            "Saving without changes must keep the initial choices");
        Check(saved!.Providers.Select(p => p.Id).SequenceEqual(["codex", "claude", "opencode", "gemini"])
            && saved.Providers.Select(p => p.Enabled).SequenceEqual([false, true, true, true]),
            "The saved providers must follow the list order and its check marks");
        Check(states.All(s => s.Preference.Enabled || s.Definition.Id == "codex") && !states[2].Preference.AlertsEnabled,
            "The form must edit copies, not the live preferences");
        Check(form.DialogResult == DialogResult.OK, "Saving must accept the dialog");
    }

    private static void AlertEditing()
    {
        var states = DefaultStates();
        TrayPreferences? saved = null;
        var rules = new List<AlertRule> { new("claude", MetricWindow.Session, true, 80) };
        using var form = Open(states, null, WidgetLayout.SingleRow, false, (p, _) => saved = p, rules, AppLanguage.English);
        var list = Find<ListView>(form, _ => true);
        var editor = Find<AlertLimitsEditor>(form, _ => true);
        var receive = Find<CheckBox>(editor, box => box.Text == Texts.ReceiveAlerts);
        Check(Combo(form, Texts.Theme).SelectedIndex == 0 && Combo(form, Texts.WidgetLayout).SelectedIndex == 0
            && Combo(form, Texts.Language).SelectedIndex == 1 && !editor.HasEnabledRows == false,
            "Defaults: Windows theme, one row, English; Claude has one enabled limit");

        Select(list, 3);
        Check(receive.Checked && editor.Text == Texts.AlertsFor("OpenCode Go") && !editor.HasEnabledRows,
            "OpenCode has no saved limits, so every row starts unchecked");
        var windows = new[] { MetricWindow.Session, MetricWindow.Weekly, MetricWindow.Monthly };
        var boxes = windows.Select(w => Find<CheckBox>(editor, box => box.Text == Texts.Window(w))).ToArray();
        var percents = windows.Select(w => Find<NumericUpDown>(editor,
            n => n.AccessibleName == Texts.ThresholdFor(Texts.Window(w)))).ToArray();
        Check(percents.All(n => !n.Enabled && n.Value == AlertRuleCatalog.DefaultPercent), "Disabled rows use the default percent");
        boxes[0].Checked = true;
        Application.DoEvents();
        Check(percents[0].Enabled && editor.HasEnabledRows
            && list.Items[3].SubItems[2].Text == $"{Texts.WindowTag(MetricWindow.Session)} 90%",
            "Checking a limit must enable its percent and update the summary");
        percents[0].Value = 92;
        boxes[2].Checked = true;
        percents[2].Value = 55;
        Check(list.Items[3].SubItems[2].Text.Contains("92%") && list.Items[3].SubItems[2].Text.Contains("55%"),
            "Changing percents must update the summary");
        boxes[2].Checked = false;
        Check(!percents[2].Enabled, "Unchecking a limit must disable its percent");

        receive.Checked = false;
        Check(list.Items[3].SubItems[2].Text == Texts.DisabledSummary && !editor.HasEnabledRows == false,
            "Turning alerts off must show a dash");
        var table = Find<TableLayoutPanel>(editor, t => t.ColumnCount == 3);
        Check(!table.Enabled, "With alerts off the limit rows must be disabled");
        Select(list, 0);
        Select(list, 3);
        Check(!receive.Checked && !table.Enabled, "Reselecting must show alerts as off");
        receive.Checked = true;
        Check(table.Enabled && list.Items[3].SubItems[2].Text.Contains("92%"), "Turning alerts on must restore the limits");

        Select(list, 0);
        Check(!boxes.Any(box => box.IsHandleCreated && box.Parent is not null && !box.IsDisposed),
            "Rows of the previous provider must be disposed");
        Press(form, Texts.Save).PerformClick();
        var effective = saved!.EffectiveAlertRules;
        Check(effective.Contains(new AlertRule("opencode", MetricWindow.Session, true, 92))
            && effective.Contains(new AlertRule("opencode", MetricWindow.Monthly, false, 55))
            && effective.Contains(new AlertRule("claude", MetricWindow.Session, true, 80)),
            "Edited limits must be saved");
        Check(saved.Providers.Single(p => p.Id == "opencode").AlertsEnabled, "Alerts flag must be saved");

        // Editor suelto: casos que la ventana no produce.
        var all = new List<AlertRule>();
        using var lone = new AlertLimitsEditor(all);
        int changes = 0;
        lone.Changed += () => changes++;
        lone.Commit();
        Check(changes == 0 && all.Count == 0, "Committing with no provider must do nothing");
        lone.ShowProvider(null, null);
        var none = Find<CheckBox>(lone, _ => true);
        none.Checked = true;
        Check(!lone.Visible && all.Count == 0, "Toggling alerts without a provider must do nothing");
        var other = new ProviderPreference { Id = "other", AlertsEnabled = true };
        lone.ShowProvider(other, null);
        Check(lone.Visible && !lone.HasEnabledRows, "A preference without a name shows no rows");
        lone.ShowProvider(other, "Otro");
        Check(!lone.HasEnabledRows && Descendants(lone).OfType<NumericUpDown>().Count() == 0,
            "A provider without limits shows no rows");
        lone.Commit();
        Check(changes >= 3 && all.Count == 0, "Committing a provider without rows adds no rules");
    }

    private static void ConnectionChecks()
    {
        var claudeDefinition = ProviderSources.All[0];
        // Éxito, y el estado de la lista se actualiza.
        var states = DefaultStates();
        var pending = new TaskCompletionSource<ProviderReading>();
        int calls = 0;
        using (var form = Open(states, null, WidgetLayout.SingleRow, false, (_, _) => { }, null, null,
            definition => { calls++; return pending.Task; }))
        {
            var list = Find<ListView>(form, _ => true);
            var link = Find<LinkLabel>(form, _ => true);
            var status = link.Parent!.Controls.OfType<Label>().Single(l => l is not LinkLabel);
            ClickCheck(link);
            Check(status.Text == Texts.Checking && !link.Enabled && calls == 1, "A running check must show Comprobando");
            ClickCheck(link);
            Check(calls == 1, "A second check while one runs must be ignored");
            Select(list, 1);
            Check(status.Text == "" && !link.Enabled, "Changing the selection mid-check clears the text and keeps the link off");
            pending.SetResult(Connected());
            Pump(() => link.Enabled);
            Check(list.Items[0].SubItems[1].Text == Texts.Connected && status.Text == "",
                "The finished check must update its own row but not another provider's status text");
            Select(list, 0);
            Check(status.Text == "", "Selecting clears the previous message");
        }

        // Error de lectura: se muestra «No conectado: …».
        states = DefaultStates();
        using (var form = Open(states, null, WidgetLayout.SingleRow, false, (_, _) => { }, null, null,
            _ => Task.FromResult(new ProviderReading([], new ProviderError(ErrorCode.NoLimits)))))
        {
            var link = Find<LinkLabel>(form, _ => true);
            var status = link.Parent!.Controls.OfType<Label>().Single(l => l is not LinkLabel);
            ClickCheck(link);
            Pump(() => link.Enabled);
            Check(status.Text == Texts.NotConnectedWith(new ProviderError(ErrorCode.NoLimits).Message),
                "A failed reading must say why it is not connected");
            Check(Find<ListView>(form, _ => true).Items[0].SubItems[1].Text == Texts.NotConnected, "Failed row status");
        }

        // Cada excepción esperada se trata como fallo de comprobación.
        Exception[] errors = [new IOException(), new UnauthorizedAccessException(), new Win32Exception(2),
            new OperationCanceledException()];
        foreach (var error in errors)
        {
            using var form = Open(DefaultStates(), null, WidgetLayout.SingleRow, false, (_, _) => { }, null, null,
                _ => Task.FromException<ProviderReading>(error));
            var link = Find<LinkLabel>(form, _ => true);
            var status = link.Parent!.Controls.OfType<Label>().Single(l => l is not LinkLabel);
            ClickCheck(link);
            Pump(() => link.Enabled);
            Check(status.Text == Texts.NotConnectedWith(new ProviderError(ErrorCode.CheckFailed).Message),
                $"{error.GetType().Name} must be reported as a failed check");
        }

        // Proveedor bloqueado por límite de consultas.
        states = DefaultStates();
        var retry = DateTimeOffset.Now.AddMinutes(10);
        states[0].Queries.ReadAsync(claudeDefinition, d => Task.FromResult(
            new ProviderReading([], new ProviderError(ErrorCode.Limited, d.Name, RetryAt: retry), retry))).GetAwaiter().GetResult();
        int blockedCalls = 0;
        using (var form = Open(states, null, WidgetLayout.SingleRow, false, (_, _) => { }, null, null,
            _ => { blockedCalls++; return Task.FromResult(Connected()); }))
        {
            var link = Find<LinkLabel>(form, _ => true);
            var status = link.Parent!.Controls.OfType<Label>().Single(l => l is not LinkLabel);
            ClickCheck(link);
            Check(status.Text == new ProviderError(ErrorCode.Limited, "Claude", RetryAt: states[0].Queries.BlockedUntil).Message
                && blockedCalls == 0 && link.Enabled, "A blocked provider must explain the wait without reading");
        }

        // Consulta ya en curso desde fuera del formulario.
        states = DefaultStates();
        var outside = new TaskCompletionSource<ProviderReading>();
        var running = states[0].Queries.ReadAsync(claudeDefinition, _ => outside.Task);
        using (var form = Open(states, null, WidgetLayout.SingleRow, false, (_, _) => { }, null, null,
            _ => Task.FromResult(Connected())))
        {
            var link = Find<LinkLabel>(form, _ => true);
            var status = link.Parent!.Controls.OfType<Label>().Single(l => l is not LinkLabel);
            ClickCheck(link);
            Check(status.Text == Texts.QueryInProgress, "A query in progress must be reported");
            outside.SetResult(Connected());
            running.GetAwaiter().GetResult();
        }

        // Sin selección no se comprueba nada.
        using (var form = Open(DefaultStates(), null, WidgetLayout.SingleRow, false, (_, _) => { }, null, null,
            _ => throw new InvalidOperationException("must not read")))
        {
            var list = Find<ListView>(form, _ => true);
            list.SelectedItems[0].Selected = false;
            Application.DoEvents();
            ClickCheck(Find<LinkLabel>(form, _ => true));
        }

        // La ventana se destruye mientras la comprobación sigue en curso.
        var late = new TaskCompletionSource<ProviderReading>();
        var closing = Open(DefaultStates(), null, WidgetLayout.SingleRow, false, (_, _) => { }, null, null, _ => late.Task);
        ClickCheck(Find<LinkLabel>(closing, _ => true));
        closing.Dispose();
        late.SetResult(Connected());
        for (int i = 0; i < 10; i++) { Application.DoEvents(); Thread.Sleep(5); }
        Check(closing.IsDisposed, "The form must stay disposed after a late reading");
    }

    private static void SavingAndCancelling()
    {
        // Cada combinación de tema, distribución e idioma elegida se guarda.
        (int Theme, bool? Dark)[] themes = [(0, null), (1, false), (2, true)];
        foreach (var (theme, dark) in themes)
        {
            TrayPreferences? saved = null;
            bool? startup = null;
            using var form = Open(DefaultStates(), null, WidgetLayout.SingleRow, true, (p, s) => { saved = p; startup = s; });
            Combo(form, Texts.Theme).SelectedIndex = theme;
            Combo(form, Texts.WidgetLayout).SelectedIndex = theme == 2 ? 0 : 1;
            Combo(form, Texts.Language).SelectedIndex = theme == 1 ? 1 : 0;
            Find<CheckBox>(form, box => box.Text == Texts.StartWithWindows).Checked = false;
            Press(form, Texts.Save).PerformClick();
            Check(saved is not null && saved.DarkMode == dark && startup == false
                && saved.Layout == (theme == 2 ? WidgetLayout.SingleRow : WidgetLayout.TwoRows)
                && saved.Language == (theme == 1 ? AppLanguage.English : AppLanguage.Spanish),
                $"Theme choice {theme} must be saved with its layout and language");
        }

        // Cancelar no guarda.
        bool called = false;
        using (var form = Open(DefaultStates(), false, WidgetLayout.SingleRow, true, (_, _) => called = true))
        {
            Check(Combo(form, Texts.Theme).SelectedIndex == 1, "Light theme must be preselected");
            Combo(form, Texts.Theme).SelectedIndex = 2;
            Press(form, Texts.Cancel).PerformClick();
            Check(!called && form.DialogResult == DialogResult.Cancel, "Cancelling must not save");
        }

        // Un fallo de escritura avisa y deja la ventana abierta.
        foreach (Exception error in new Exception[] { new IOException(), new UnauthorizedAccessException(), new SecurityException() })
        {
            using var form = Open(DefaultStates(), null, WidgetLayout.SingleRow, false, (_, _) => throw error);
            CloseMessageBoxWhenShown(form.Text);
            Press(form, Texts.Save).PerformClick();
            Check(form.DialogResult != DialogResult.OK && !form.IsDisposed && form.Visible,
                $"{error.GetType().Name} while saving must keep the window open");
        }
    }

    private static void Edges()
    {
        // Sin proveedores: no hay selección ni filas.
        using (var empty = Open([], null, WidgetLayout.SingleRow, false, (_, _) => { }))
        {
            Check(Find<ListView>(empty, _ => true).Items.Count == 0 && !Find<AlertLimitsEditor>(empty, _ => true).Visible,
                "A form without providers shows an empty list");
            typeof(ConfigurationForm).GetMethod("OnDpiChanged", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(empty, [System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(DpiChangedEventArgs))]);
            Application.DoEvents();
        }

        // Sin crear el control, ajustar filas no hace nada.
        var states = DefaultStates();
        using var hidden = new ConfigurationForm(states, null, WidgetLayout.SingleRow, false, (_, _) => { }, null, null
#if DEBUG
            , null
#endif
            );
        var fit = typeof(ConfigurationForm).GetMethod("FitProviderRows", BindingFlags.Instance | BindingFlags.NonPublic)!;
        fit.Invoke(hidden, null);
        var hiddenList = Find<ListView>(hidden, _ => true);
        Check(!hiddenList.IsHandleCreated, "Fitting rows before the handle exists must not create it");

        // DPI: las filas se reajustan después del cambio.
        using var form = Open(states, null, WidgetLayout.SingleRow, false, (_, _) => { });
        var list = Find<ListView>(form, _ => true);
        int before = list.Height;
        typeof(ConfigurationForm).GetMethod("OnDpiChanged", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(form, [System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(DpiChangedEventArgs))]);
        Application.DoEvents();
        Check(list.Items[^1].Bounds.Bottom <= list.ClientSize.Height,
            $"Refitting rows must keep every provider visible ({list.Items[^1].Bounds.Bottom} vs {list.ClientSize.Height}, was {before}, now {list.Height})");
        Check(list.Columns.Cast<ColumnHeader>().Sum(column => column.Width) == list.ClientSize.Width,
            "Columns must fill the list width");
        list.Width = 0;
        list.Width = 400;
        Application.DoEvents();
        Check(list.Columns.Cast<ColumnHeader>().Sum(column => column.Width) == list.ClientSize.Width,
            "Columns must refit after the list is resized");
    }
}
