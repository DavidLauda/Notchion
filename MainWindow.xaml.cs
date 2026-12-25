using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Notchion;

public partial class MainWindow : Window
{
    private readonly DispatcherTimer hover = new() { Interval = TimeSpan.FromMilliseconds(150) };
    private readonly DispatcherTimer dismiss = new() { Interval = TimeSpan.FromMilliseconds(450) };
    private readonly DispatcherTimer desktop = new() { Interval = TimeSpan.FromSeconds(1) };
    private NotchTask[] tasks = [];
    private bool expanded;
    private DateTime displayedDate;
    private Rect lastWorkArea;
    private BoardFont boardFont = BoardFont.Load();

    public MainWindow()
    {
        Application.Current.Resources["BoardFont"] = boardFont.Family;
        InitializeComponent();
        SourceInitialized += (_, _) => RegisterShortcut();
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
            if (!PointerOverPanelOrMenu() && Pin.IsChecked != true && !configuring)
                SetExpanded(false);
        };
        desktop.Tick += (_, _) => RefreshDesktop();
        Loaded += OnLoaded;
        IsVisibleChanged += (_, _) =>
        {
            if (!IsVisible)
                CloseStatusMenu();
        };
        Closed += (_, _) =>
        {
            RemoveShortcut();
            Agenda.Stop();
            CloseStatusMenu();
            desktop.Stop();
            hover.Stop();
            dismiss.Stop();
            notionRefresh.Stop();
            lifetime.Cancel();
            lifetime.Dispose();
        };
    }

    private void PositionPanel()
    {
        var workArea = lastWorkArea = SystemParameters.WorkArea;
        Width = Math.Min(366, workArea.Width);
        Height = Math.Min(450, workArea.Height - 12);
        Left = workArea.Left + (workArea.Width - Width) / 2;
        Top = workArea.Top + 6;
        Details.Width = Width - 2;
        Details.HorizontalAlignment = HorizontalAlignment.Center;
        Details.VerticalAlignment = VerticalAlignment.Top;
        if (expanded)
            AnimateSize(WidthProperty, Width);
        UpdatePanelHeight();
    }

    private void SwitchView(object sender, RoutedEventArgs e)
    {
        CloseStatusMenu();
        bool calendar = CalendarToggle.IsChecked == true;
        TaskHeading.Visibility = TaskFooter.Visibility = calendar ? Visibility.Collapsed : Visibility.Visible;
        CalendarHeading.Visibility = Agenda.Visibility = calendar ? Visibility.Visible : Visibility.Collapsed;
        UpdatePanelHeight();
    }

    private void UpdatePanelHeight()
    {
        if (CalendarToggle.IsChecked == true)
        {
            TaskBody.Visibility = Visibility.Collapsed;
            if (Details.Height != Height - 2)
            {
                Details.Height = Height - 2;
                if (expanded) AnimateSize(HeightProperty, Height);
            }
            return;
        }
        bool showFeedback = Feedback.Visibility == Visibility.Visible;
        TaskScroll.Visibility = tasks.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        bool showBody = tasks.Length > 0 || showFeedback;
        TaskBody.Visibility = showBody ? Visibility.Visible : Visibility.Collapsed;

        double contentHeight = HeaderRow.Height.Value + FooterRow.Height.Value;
        if (showBody)
        {
            contentHeight += TaskBody.Padding.Top + TaskBody.Padding.Bottom + TaskBody.BorderThickness.Top;
            contentHeight += tasks.Length * (double)FindResource("TaskRowHeight");
            if (showFeedback)
            {
                Feedback.Measure(new Size(Details.Width - TaskBody.Padding.Left - TaskBody.Padding.Right,
                    double.PositiveInfinity));
                contentHeight += Math.Ceiling(Feedback.DesiredSize.Height);
            }
        }

        double target = Math.Min(Height - 2, contentHeight);
        if (Details.Height == target)
            return;
        Details.Height = target;
        if (expanded)
            AnimateSize(HeightProperty, target + 2);
    }

    private void RefreshDesktop()
    {
        UpdateCompact();
        if (SystemParameters.WorkArea != lastWorkArea)
            PositionPanel();
        if (displayedDate != DateTime.Today && !notionBusy && !configuring)
        {
            if (notion is null)
                LoadSamples();
            else if (lastRefreshDate != DateTime.Today)
                _ = RefreshNotionAsync();
        }

        if (configuring)
            return;

        if (FullscreenDetector.CoversPrimaryDisplay() && !(expanded && IsActive))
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
        SetTasks(DateTime.Today,
        [
            new("Review the landing page", "10:30 AM"),
            new("Send mockups to Maya", "2:00 PM"),
            new("Pick up groceries", "6:15 PM"),
            new("Water the plants", "8:00 AM", true),
            new("Plan the week", "9:00 AM", true)
        ]);
    }

    private void UpdateProgress()
    {
        int completed = tasks.Count(task => task.Done);
        int remaining = tasks.Length - completed;
        var filter = notion?.EffectiveDateFilter;
        bool todayOnly = (filter is null || filter is { Range: DueDateRange.Today, IncludeOverdue: false }) &&
            !tasks.Any(task => task.IsUndated);
        TitleLabel.Text = todayOnly ? "Today" : "Tasks";
        taskSummary = tasks.Length == 0 ? (notionBusy ? "Syncing…" : "No tasks") :
            remaining == 0 ? "All done!" : todayOnly ? $"{remaining} left today" : $"{remaining} left";
        ProgressLabel.Text = tasks.Length == 0
            ? (notionBusy ? "Loading tasks…" : "No tasks to show")
            : remaining == 0 && todayOnly ? "All done for today" : $"{completed} of {tasks.Length} complete";
        UpdateCompact();
        double fraction = tasks.Length == 0 ? 0 : (double)completed / tasks.Length;
        bool animate = IsLoaded && SystemParameters.ClientAreaAnimation;
        SmallRing.SetProgress(fraction, animate);
        TaskProgress.Value = fraction;
    }

    private void EnterShell(object sender, MouseEventArgs e)
    {
        dismiss.Stop();
        if (!expanded)
            hover.Start();
    }

    private bool PointerOverPanelOrMenu()
    {
        if (statusMenu is not { IsOpen: true } menu)
            return Shell.IsMouseOver;
        return new Rect(Shell.RenderSize).Contains(Mouse.GetPosition(Shell)) ||
               new Rect(menu.RenderSize).Contains(Mouse.GetPosition(menu));
    }

    private void LeaveShell(object sender, MouseEventArgs e)
    {
        hover.Stop();
        if (expanded && Pin.IsChecked != true && statusMenu is null)
            dismiss.Start();
    }

    private void SetExpanded(bool open)
    {
        hover.Stop();
        dismiss.Stop();
        if (!open)
            CloseStatusMenu();
        if (expanded == open)
            return;

        expanded = open;
        if (!open)
            Pin.IsChecked = false;
        bool moveFocus = IsKeyboardFocusWithin;
        Compact.Visibility = open ? Visibility.Collapsed : Visibility.Visible;
        Details.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        AnimateSize(WidthProperty, open ? Width : Compact.Width + 2);
        AnimateSize(HeightProperty, open ? Details.Height + 2 : Compact.Height + 2);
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
        if (e.Key == Key.N && Keyboard.Modifiers == ModifierKeys.Control && notion != null)
        {
            e.Handled = true;
            CaptureNote(this, e);
            return;
        }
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
    private void ResetTasks(object sender, RoutedEventArgs e) => LoadSamples();
    private void QuitApp(object sender, RoutedEventArgs e) => Close();
}
