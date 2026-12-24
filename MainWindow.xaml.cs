using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Notchion;

public partial class MainWindow : Window
{
    private sealed class SampleTask(string title, string time, bool done = false)
    {
        public string Title { get; } = title;
        public string Time { get; } = time;
        public bool Done { get; set; } = done;
    }

    private readonly DispatcherTimer hover = new() { Interval = TimeSpan.FromMilliseconds(150) };
    private readonly DispatcherTimer dismiss = new() { Interval = TimeSpan.FromMilliseconds(450) };
    private readonly DispatcherTimer desktop = new() { Interval = TimeSpan.FromSeconds(1) };
    private SampleTask[] tasks = [];
    private bool expanded;
    private DateTime displayedDate;
    private Rect lastWorkArea;

    public MainWindow()
    {
        InitializeComponent();
        PositionPanel();
        LoadSamples();
        hover.Tick += (_, _) =>
        {
            hover.Stop();
            if (Shell.IsMouseOver)
                SetExpanded(true);
        };
        dismiss.Tick += (_, _) =>
        {
            dismiss.Stop();
            if (!Shell.IsMouseOver && Pin.IsChecked != true)
                SetExpanded(false);
        };
        desktop.Tick += (_, _) => RefreshDesktop();
        Loaded += (_, _) => desktop.Start();
        Closed += (_, _) =>
        {
            desktop.Stop();
            hover.Stop();
            dismiss.Stop();
        };
    }

    private void PositionPanel()
    {
        var workArea = lastWorkArea = SystemParameters.WorkArea;
        Width = Math.Min(376, workArea.Width);
        Height = Math.Min(373, workArea.Height - 12);
        Left = workArea.Left + (workArea.Width - Width) / 2;
        Top = workArea.Top + 6;
        Details.Width = Width - 24;
        Details.Height = Height - 2;
        Details.HorizontalAlignment = HorizontalAlignment.Center;
        Details.VerticalAlignment = VerticalAlignment.Top;
        if (expanded)
        {
            Shell.Width = Width;
            Shell.Height = Height;
        }
    }

    private void RefreshDesktop()
    {
        if (SystemParameters.WorkArea != lastWorkArea)
            PositionPanel();
        if (displayedDate != DateTime.Today)
            LoadSamples();

        if (FullscreenDetector.CoversPrimaryDisplay())
        {
            if (IsVisible)
            {
                SetExpanded(false);
                Hide();
            }
        }
        else if (!IsVisible)
        {
            Show();
        }
    }

    private void LoadSamples()
    {
        displayedDate = DateTime.Today;
        DateLabel.Text = displayedDate.ToString("ddd, MMM d");
        tasks =
        [
            new("Review the landing page", "10:30 AM"),
            new("Send mockups to Maya", "2:00 PM"),
            new("Pick up groceries", "6:15 PM"),
            new("Water the plants", "8:00 AM", true),
            new("Plan the week", "9:00 AM", true)
        ];
        TaskList.ItemsSource = tasks;
        UpdateProgress();
    }

    private void UpdateProgress()
    {
        int completed = tasks.Count(task => task.Done);
        int remaining = tasks.Length - completed;
        Summary.Text = remaining == 0 ? "All done!" : $"{remaining} left today";
        ProgressLabel.Text = remaining == 0 ? "All done for today" : $"{completed} of {tasks.Length} complete";
        System.Windows.Automation.AutomationProperties.SetName(Compact, $"Open tasks, {Summary.Text}");
        double fraction = (double)completed / tasks.Length;
        bool animate = IsLoaded && SystemParameters.ClientAreaAnimation;
        SmallRing.SetProgress(fraction, animate);
        LargeRing.SetProgress(fraction, animate);
    }

    private void EnterShell(object sender, MouseEventArgs e)
    {
        dismiss.Stop();
        if (!expanded)
            hover.Start();
    }

    private void LeaveShell(object sender, MouseEventArgs e)
    {
        hover.Stop();
        if (expanded && Pin.IsChecked != true)
            dismiss.Start();
    }

    private void SetExpanded(bool open)
    {
        hover.Stop();
        dismiss.Stop();
        if (expanded == open)
            return;

        expanded = open;
        if (!open)
            Pin.IsChecked = false;
        bool moveFocus = IsKeyboardFocusWithin;
        Compact.Visibility = open ? Visibility.Collapsed : Visibility.Visible;
        Details.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        AnimateSize(WidthProperty, open ? Width : Compact.Width + 2);
        AnimateSize(HeightProperty, open ? Height : Compact.Height + 2);
        var incoming = open ? (UIElement)Details : Compact;
        if (SystemParameters.ClientAreaAnimation)
        {
            var fade = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
            fade.KeyFrames.Add(new DiscreteDoubleKeyFrame(0, TimeSpan.Zero));
            fade.KeyFrames.Add(new LinearDoubleKeyFrame(0, TimeSpan.FromMilliseconds(open ? 85 : 20)));
            fade.KeyFrames.Add(new LinearDoubleKeyFrame(1, TimeSpan.FromMilliseconds(open ? 195 : 130)));
            incoming.BeginAnimation(OpacityProperty, fade);
        }
        if (moveFocus)
        {
            if (open)
                Pin.Focus();
            else
                Compact.Focus();
        }
    }

    private void AnimateSize(DependencyProperty property, double target)
    {
        var start = (double)Shell.GetValue(property);
        Shell.SetValue(property, target);
        Shell.BeginAnimation(property, SystemParameters.ClientAreaAnimation
            ? new DoubleAnimation(start, target, TimeSpan.FromMilliseconds(expanded ? 215 : 165))
              {
                  EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                  FillBehavior = FillBehavior.Stop
              }
            : null);
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            SetExpanded(false);
            e.Handled = true;
        }
    }

    private void PinClicked(object sender, RoutedEventArgs e)
    {
        if (Pin.IsChecked != true && !Shell.IsMouseOver)
            dismiss.Start();
    }

    private void OpenPanel(object sender, RoutedEventArgs e) => SetExpanded(true);
    private void CollapsePanel(object sender, RoutedEventArgs e) => SetExpanded(false);
    private void TaskClicked(object sender, RoutedEventArgs e) => UpdateProgress();
    private void ResetTasks(object sender, RoutedEventArgs e) => LoadSamples();
    private void QuitApp(object sender, RoutedEventArgs e) => Close();
}
