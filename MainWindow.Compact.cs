using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace Notchion;

public partial class MainWindow
{
    private const int ShortcutId = 0x4E43;
    private const int HotKeyMessage = 0x0312;
    private HwndSource? shortcutSource;
    private string shortcutText = "Shortcut unavailable";
    private readonly FocusSession focus = new();
    private string taskSummary = "";
    private DateTime savedUntil;
    private static readonly Geometry ClockIcon = Geometry.Parse("M 8,1 A 7,7 0 1 1 7.99,1 M 8,4 V 8 L 11,10");
    private static readonly Geometry DateIcon = Geometry.Parse("M 1,3 H 15 V 16 H 1 Z M 1,7 H 15 M 5,1 V 5 M 11,1 V 5");

    [DllImport("user32.dll")]
    private static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);
    [DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(IntPtr window, int id);

    private void RegisterShortcut()
    {
        var handle = new WindowInteropHelper(this).Handle;
        const uint CtrlAltNoRepeat = 0x4003;
        if (RegisterHotKey(handle, ShortcutId, CtrlAltNoRepeat, 0x4E)) shortcutText = "Ctrl+Alt+N";
        else if (RegisterHotKey(handle, ShortcutId, CtrlAltNoRepeat, 0x20)) shortcutText = "Ctrl+Alt+Space";
        else return;
        shortcutSource = HwndSource.FromHwnd(handle);
        shortcutSource?.AddHook(ShortcutMessage);
        Compact.ToolTip = $"Toggle notch · {shortcutText}";
    }

    private void RemoveShortcut()
    {
        if (shortcutSource is not { IsDisposed: false } source) return;
        UnregisterHotKey(source.Handle, ShortcutId);
        source.RemoveHook(ShortcutMessage);
    }

    private IntPtr ShortcutMessage(IntPtr hwnd, int message, IntPtr id, IntPtr data, ref bool handled)
    {
        if (message == HotKeyMessage && id.ToInt32() == ShortcutId)
        {
            handled = true;
            if (!configuring)
            {
                if (!IsVisible) Show();
                SetExpanded(!expanded);
                if (expanded)
                {
                    Activate();
                    Keyboard.Focus(CalendarToggle);
                }
            }
        }
        return IntPtr.Zero;
    }

    private void CaptureNote(object sender, RoutedEventArgs e)
    {
        if (configuring || notion == null) return;
        CloseStatusMenu();
        var dialog = new QuickNoteWindow(notion);
        ShowPanelDialog(dialog);
        if (dialog.DialogResult != true) return;
        savedUntil = DateTime.UtcNow.AddSeconds(4);
        Agenda.InvalidateWeek();
        UpdateCompact();
    }

    private void OpenTimer(object sender, RoutedEventArgs e)
    {
        if (configuring) return;
        ShowPanelDialog(new FocusWindow(focus));
        UpdateCompact();
    }

    private void UpdateCompact()
    {
        var utc = DateTime.UtcNow;
        var now = utc.ToLocalTime();
        string clock = focus.Clock(utc);
        bool timing = focus.Running || focus.Paused;
        bool completed = focus.Finished && utc - focus.Deadline < TimeSpan.FromMinutes(1);
        TimerLabel.Text = timing ? " " + clock : focus.Finished ? " Done" : "";
        string title = taskSummary, detail = "";
        Geometry? icon = null;
        if (utc < savedUntil) title = "Note saved";
        else if (timing || completed)
        {
            title = completed ? focus.Label + " done" : focus.Paused ? "Paused" : focus.Label;
            detail = timing ? " " + clock : "";
            icon = ClockIcon;
        }
        else if (Agenda.Upcoming(now) is { } item)
        {
            title = item.Title.ReplaceLineEndings(" ");
            int minutes = (int)Math.Ceiling((item.Start - now).TotalMinutes);
            detail = minutes <= 0 ? " · now" : $" · in {minutes} min";
            icon = DateIcon;
        }
        if (Summary.Text == title && DetailText.Text == detail && CompactIcon.Data == icon) return;
        Summary.Text = title;
        DetailText.Text = detail;
        CompactIcon.Data = icon;
        CompactIcon.Visibility = icon == null ? Visibility.Collapsed : Visibility.Visible;
        SmallRing.Visibility = icon == null ? Visibility.Visible : Visibility.Collapsed;
        Summary.MaxWidth = icon == DateIcon ? 144 : 111;
        double width = icon == DateIcon ? 286 : icon == ClockIcon ? 178 : 160;
        width = Math.Min(width, Width - 2);
        if (Compact.Width != width)
        {
            Compact.Width = width;
            if (!expanded) AnimateSize(WidthProperty, width + 2);
        }
        AutomationProperties.SetName(Compact, $"Open Notchion, {title}{detail}");
    }
}
