using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.Sockets;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace Notchion;

public partial class CalendarAgenda : UserControl
{
    public static readonly DependencyProperty CaptionProperty = DependencyProperty.Register(
        nameof(Caption), typeof(string), typeof(CalendarAgenda), new PropertyMetadata("Notion Calendar"));
    public string Caption
    {
        get => (string)GetValue(CaptionProperty);
        private set => SetValue(CaptionProperty, value);
    }

    private readonly CalendarClient client = new();
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMinutes(1) };
    private readonly CancellationTokenSource lifetime = new();
    private readonly HashSet<string> hidden = CalendarPreferences.Load();
    private CancellationTokenSource? login;
    private DateTime selected = DateTime.Today, lastToday = DateTime.Today, lastAttempt;
    private CalendarWeek? week;
    private CalendarWeek? current;
    private DateTime currentRead;
    private bool invalidated;
    private bool loaded, busy, filtering, editing;
    private string? lastDestination;
    private string? error;
    private DateTime Monday => CalendarWeek.StartOf(selected);

    public CalendarAgenda()
    {
        InitializeComponent();
        IsVisibleChanged += (_, _) => { if (IsVisible) CheckSchedule(); };
        timer.Tick += (_, _) => CheckSchedule();
    }

    internal void Start()
    {
        timer.Start();
        CheckSchedule();
    }

    internal void InvalidateWeek()
    {
        invalidated = true;
        currentRead = DateTime.MinValue;
        if (!busy && IsVisible) CheckSchedule();
    }

    internal CalendarEntry? Upcoming(DateTime now) =>
        client.Connected && DateTime.UtcNow - currentRead < TimeSpan.FromMinutes(15)
            ? current?.Upcoming(now, hidden) : null;

    public void Stop()
    {
        timer.Stop();
        lifetime.Cancel();
    }

    private void CheckSchedule()
    {
        if (editing) return;
        if (!loaded)
        {
            try { client.Load(); }
            catch (Exception ex) when (ex is Win32Exception or JsonException)
            {
                error = "Couldn’t load calendar access. Connect again.";
            }
            loaded = true;
        }
        if (lastToday != DateTime.Today)
        {
            if (selected == lastToday) selected = DateTime.Today;
            lastToday = DateTime.Today;
        }
        if (!busy && client.Connected)
        {
            bool currentExpired = current?.Monday != CalendarWeek.StartOf(DateTime.Today) ||
                DateTime.UtcNow - currentRead >= TimeSpan.FromMinutes(5);
            if (IsVisible && !filtering && (invalidated || DateTime.UtcNow - lastAttempt >= TimeSpan.FromMinutes(5) ||
                    week?.Monday != Monday && error == null))
                _ = LoadWeek();
            else if (currentExpired && (!IsVisible || Monday != CalendarWeek.StartOf(DateTime.Today)))
                _ = LoadWeek(background: true);
            else if (IsVisible) Render();
        }
        else if (IsVisible) Render();
    }

    private async Task LoadWeek(bool connect = false, bool background = false)
    {
        if (busy) return;
        busy = true;
        error = null;
        lastAttempt = DateTime.UtcNow;
        DateTime requested = background ? CalendarWeek.StartOf(DateTime.Today) : Monday;
        invalidated = false;
        if (connect) login = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        Render();
        try
        {
            if (login != null)
            {
                await client.ConnectAsync(login.Token);
                login.Dispose();
                login = null;
                Render();
            }
            var received = await client.GetWeekAsync(requested, lifetime.Token);
            if (received.Monday == CalendarWeek.StartOf(DateTime.Today))
            {
                current = received;
                currentRead = DateTime.UtcNow;
            }
            if (!background || requested == Monday) week = received;
        }
        catch (NotionException ex) { error = ex.Message; }
        catch (OperationCanceledException)
        {
            error = login?.IsCancellationRequested == true ? "Sign-in canceled." : "Calendar request timed out. Try again.";
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or SocketException)
        {
            error = "Couldn’t reach Notion Calendar. Check your connection and try again.";
        }
        catch (Exception ex) when (ex is Win32Exception or UnauthorizedAccessException)
        {
            error = "Windows couldn’t open or save the calendar connection.";
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            error = "Couldn’t read the calendar response. Try refreshing.";
        }
        finally
        {
            login?.Dispose();
            login = null;
            busy = false;
        }
        if (lifetime.IsCancellationRequested) return;
        if (client.Connected && IsVisible && (invalidated || Monday != requested && (!background || week?.Monday != Monday)))
            await LoadWeek();
        else Render();
    }

    private void Render()
    {
        bool connected = client.Connected && login == null;
        if (!connected) filtering = false;
        Welcome.Visibility = connected ? Visibility.Collapsed : Visibility.Visible;
        Schedule.Visibility = connected && !filtering ? Visibility.Visible : Visibility.Collapsed;
        SourcesPanel.Visibility = filtering ? Visibility.Visible : Visibility.Collapsed;
        Filters.Visibility = connected ? Visibility.Visible : Visibility.Collapsed;
        Filters.ToolTip = filtering ? "Back to agenda" : "Visible calendars";
        System.Windows.Automation.AutomationProperties.SetName(Filters, (string)Filters.ToolTip);
        FilterIcon.Visibility = filtering ? Visibility.Collapsed : Visibility.Visible;
        BackIcon.Visibility = filtering ? Visibility.Visible : Visibility.Collapsed;
        NewEvent.Visibility = connected && !filtering ? Visibility.Visible : Visibility.Collapsed;
        NewEvent.IsEnabled = !busy && week?.Sources.Any(s => s.CanWrite) == true;
        NewEvent.ToolTip = busy ? "Loading calendars…" : NewEvent.IsEnabled ? "New event" : "No writable calendars available";
        Reload.Visibility = connected && !filtering ? Visibility.Visible : Visibility.Collapsed;
        Reload.IsEnabled = !busy;
        Forget.Visibility = filtering ? Visibility.Visible : Visibility.Collapsed;
        Filters.IsEnabled = !busy;
        if (!connected)
        {
            Caption = "Notion Calendar";
            SignIn.Content = login != null ? "Cancel" : "Connect calendar";
            Intro.Text = login != null ? "Finish signing in to Notion in your browser." :
                error ?? "See your connected calendars here. Sign in with Notion to read your events.";
            return;
        }
        if (filtering)
        {
            Caption = "Choose which calendars to show";
            return;
        }

        var entries = week?.Monday == Monday ? week.Entries.Where(e => !hidden.Contains(e.Source.Key)).ToArray() : [];
        var rows = entries.Where(e => e.On(selected)).ToArray();
        Caption = selected.ToString("ddd, MMM d") + (busy ? " · Syncing…" : $" · {rows.Length} event{(rows.Length == 1 ? "" : "s")}");
        Month.Text = selected.ToString("MMMM yyyy");
        Days.ItemsSource = Enumerable.Range(0, 7).Select(i =>
        {
            var date = Monday.AddDays(i);
            int count = entries.Count(e => e.On(date));
            return new
            {
                Date = date, Today = date == DateTime.Today, Selected = date == selected,
                Label = $"{date:D}, {count} event{(count == 1 ? "" : "s")}",
                Dot = count > 0 ? Visibility.Visible : Visibility.Hidden
            };
        }).ToArray();
        Events.ItemsSource = rows.Select(e => new { e.Title, e.Source, Time = e.TimeOn(selected), Entry = e }).ToArray();
        string? message = error ?? (week?.Monday == Monday && week.Partial ? "Some calendars were unavailable." :
            rows.Length > 0 ? null : busy ? "Loading events…" :
            week?.Sources.Length == 0 ? "No calendars connected in Notion Calendar." :
            week?.Sources.All(s => hidden.Contains(s.Key)) == true ? "All calendars are hidden." : "No events this day.");
        Message.Text = message;
        Message.Visibility = message == null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void SelectDate(DateTime date)
    {
        bool changed = CalendarWeek.StartOf(date) != Monday;
        selected = date;
        EventScroll.ScrollToTop();
        if (changed && !busy && week?.Monday != Monday) _ = LoadWeek();
        else Render();
    }

    private void ChooseDay(object sender, RoutedEventArgs e) => SelectDate((DateTime)((Button)sender).Tag);
    private void NextWeek(object sender, RoutedEventArgs e) => SelectDate(selected.AddDays(7));
    private void PreviousWeek(object sender, RoutedEventArgs e) => SelectDate(selected.AddDays(-7));
    private void Today(object sender, RoutedEventArgs e) => SelectDate(DateTime.Today);
    private async void Refresh(object sender, RoutedEventArgs e) => await LoadWeek();

    private void NewEventClicked(object sender, RoutedEventArgs e) => OpenEvent(null);
    private void EditEvent(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: CalendarEntry { Editable: true } item }) OpenEvent(item);
    }

    private async void OpenEvent(CalendarEntry? original)
    {
        if (busy || editing || week == null || Window.GetWindow(this) is not MainWindow owner) return;
        var dialog = new NewEventWindow(client, week.Sources, hidden, selected, lastDestination, original);
        editing = true;
        try { owner.ShowPanelDialog(dialog); }
        finally { editing = false; }
        if (dialog.Submitted is not { } item)
        {
            Render();
            return;
        }

        if (original == null) lastDestination = item.Source.Key;
        else if (item.Title == original.Title && item.Start == original.Start && item.End == original.End &&
                 item.AllDay == original.AllDay) return;
        string saved = original == null ? "Event added." : "Event updated.";
        if (original != null) currentRead = DateTime.MinValue;
        selected = item.Start.Date;
        EventScroll.ScrollToTop();
        var before = week;
        await LoadWeek();
        if (lifetime.IsCancellationRequested) return;
        bool Matches(CalendarEntry entry) => entry.Source.Key == item.Source.Key &&
            entry.Title == item.Title && entry.Start == item.Start && entry.End == item.End &&
            entry.AllDay == item.AllDay && (original == null || entry.EventId == original.EventId);
        bool found = week != null && week.Monday == CalendarWeek.StartOf(item.Start) &&
            week.Entries.Count(Matches) > before.Entries.Count(Matches);
        if (!dialog.Confirmed && !found)
            error = CalendarClient.Unconfirmed;
        else if (error != null)
            error = saved + " " + error;
        else if (hidden.Contains(item.Source.Key))
            error = saved + " This calendar is hidden.";
        else if (!found)
            error = saved + " Refresh to see it in your agenda.";
        else if (selected == item.Start.Date)
        {
            Events.UpdateLayout();
            var row = week!.Entries.Where(x => !hidden.Contains(x.Source.Key) && x.On(selected)).TakeWhile(x => !Matches(x)).Count();
            if (Events.ItemContainerGenerator.ContainerFromIndex(row) is FrameworkElement element)
                element.BringIntoView();
            return;
        }
        Render();
    }

    private async void Connect(object sender, RoutedEventArgs e)
    {
        if (login != null) login.Cancel();
        else await LoadWeek(true);
    }

    private void Disconnect(object sender, RoutedEventArgs e)
    {
        try { client.Disconnect(); }
        catch (Win32Exception)
        {
            SourceError.Text = "Windows couldn’t remove calendar access.";
            return;
        }
        week = null;
        current = null;
        lastDestination = null;
        error = null;
        Sources.Children.Clear();
        Events.ItemsSource = Days.ItemsSource = null;
        Render();
    }

    private void ToggleFilters(object sender, RoutedEventArgs e)
    {
        filtering = !filtering;
        if (filtering)
        {
            SourceError.Text = "";
            BuildFilters();
        }
        Render();
    }

    private void BuildFilters()
    {
        Sources.Children.Clear();
        foreach (var source in week?.Sources ?? [])
        {
            var check = new CheckBox
            {
                Style = (Style)FindResource("CheckMark"), IsChecked = !hidden.Contains(source.Key),
                Content = new TextBlock
                {
                    Text = source.Label, Foreground = (Brush)new BrushConverter().ConvertFromString(source.Color)!,
                    TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 12
                },
                ToolTip = source.Label, Padding = new Thickness(7, 7, 7, 7)
            };
            System.Windows.Automation.AutomationProperties.SetName(check, source.Label);
            check.Click += (_, _) =>
            {
                if (check.IsChecked == true) hidden.Remove(source.Key);
                else hidden.Add(source.Key);
                SaveFilters();
            };
            Sources.Children.Add(check);
        }
    }

    private void SaveFilters()
    {
        try
        {
            CalendarPreferences.Save(hidden);
            SourceError.Text = "";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SourceError.Text = "Changes will last only until you quit.";
        }
    }

    private void ShowAll(object sender, RoutedEventArgs e)
    {
        hidden.Clear();
        SaveFilters();
        BuildFilters();
    }

    private void OpenCalendar(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo("https://calendar.notion.so/") { UseShellExecute = true }); }
        catch (Win32Exception) { error = "Couldn’t open the default browser."; Render(); }
    }
}
