using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Notchion;

public partial class FocusWindow : Window
{
    private sealed record Preset(int Minutes, bool Break = false)
    {
        public string Label => $"{(Break ? "Break" : "Focus")} · {Minutes} min";
    }

    private readonly FocusSession session;
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private static readonly Preset[] Modes = [new(25), new(45), new(50), new(5, true), new(15, true)];

    internal FocusWindow(FocusSession session)
    {
        this.session = session;
        InitializeComponent();
        Mode.ItemsSource = Modes;
        Mode.SelectedItem = Modes.First(p => p.Minutes == session.Minutes && p.Break == session.Break);
        timer.Tick += (_, _) => Render();
        timer.Start();
        Closed += (_, _) => timer.Stop();
        Render();
    }

    private void Render()
    {
        if (Mode.SelectedItem is not Preset preset) return;
        var now = DateTime.UtcNow;
        var left = session.Remaining(now);
        bool active = session.Running || session.Paused;
        Mode.IsEnabled = !active;
        Clock.Text = active || session.Finished ? session.Clock(now) : $"{preset.Minutes:00}:00";
        Progress.Value = session.Finished ? 1 : active ? 1 - left.TotalMinutes / session.Minutes : 0;
        Hint.Text = session.Finished ? session.Label + " complete" : session.Paused ? "Paused" :
            session.Running ? $"Ends at {session.Deadline.ToLocalTime():t}" : "The timer stays in the notch.";
        Stop.IsEnabled = active || session.Finished;
        Play.Content = session.Running ? "Pause" : session.Paused ? "Resume" : "Start";
    }

    private void ModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (IsLoaded && session.Finished) session.Reset();
        Render();
    }

    private void Reset(object sender, RoutedEventArgs e) { session.Reset(); Render(); }

    private void Toggle(object sender, RoutedEventArgs e)
    {
        if (Mode.SelectedItem is not Preset preset) return;
        if (session.Running || session.Paused) session.Toggle(DateTime.UtcNow);
        else session.Start(DateTime.UtcNow, preset.Minutes, preset.Break);
        if (session.Running) DialogResult = true;
        else Render();
    }
}
