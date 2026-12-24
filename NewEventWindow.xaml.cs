using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;

namespace Notchion;

public partial class NewEventWindow : Window
{
    private readonly CalendarClient client;
    private readonly HashSet<string> hidden;
    private bool saving;
    private DateTime previousStart;
    internal CalendarEntry? Submitted { get; private set; }
    internal bool Confirmed { get; private set; }

    internal NewEventWindow(CalendarClient client, CalendarSource[] sources, HashSet<string> hidden,
        DateTime selected, string? lastDestination)
    {
        this.client = client;
        this.hidden = hidden;
        InitializeComponent();
        var writable = sources.Where(s => s.CanWrite).ToArray();
        Destination.ItemsSource = writable;
        Destination.SelectedItem = writable.FirstOrDefault(s => s.Key == lastDestination && !hidden.Contains(s.Key))
            ?? writable.FirstOrDefault(s => s.IsPrimary && !hidden.Contains(s.Key))
            ?? writable.FirstOrDefault(s => !hidden.Contains(s.Key)) ?? writable.FirstOrDefault();

        var times = Enumerable.Range(0, 96).Select(i => Clock(DateTime.Today.AddMinutes(i * 15))).ToArray();
        StartTime.ItemsSource = EndTime.ItemsSource = times;
        var now = DateTime.Now;
        var minutes = selected.Date == now.Date ? Math.Min(23 * 60 + 45, (now.Hour * 4 + now.Minute / 15 + 1) * 15) : 9 * 60;
        previousStart = selected.Date.AddMinutes(minutes);
        StartDay.SelectedDate = previousStart.Date;
        StartTime.Text = Clock(previousStart);
        SetEnd(previousStart.AddHours(1));
        StartDay.SelectedDateChanged += (_, _) => MoveStart();
        StartTime.DropDownClosed += (_, _) => MoveStart();
        StartTime.LostKeyboardFocus += (_, _) => MoveStart();
        Fields.AddHandler(TextBox.TextChangedEvent, new TextChangedEventHandler((_, _) => ClearValidation()), true);
        Fields.AddHandler(ComboBox.SelectionChangedEvent, new SelectionChangedEventHandler((_, _) => ClearValidation()), true);
        EndDay.SelectedDateChanged += (_, _) => ClearValidation();
        SetZone();
        Loaded += (_, _) => EventTitle.Focus();
        Closing += (_, e) => e.Cancel = saving;
    }

    private void DestinationChanged(object sender, SelectionChangedEventArgs e) =>
        HiddenNotice.Visibility = Destination.SelectedItem is CalendarSource source && hidden.Contains(source.Key)
            ? Visibility.Visible : Visibility.Collapsed;

    private static string Clock(DateTime value) => value.ToString("HH:mm", CultureInfo.InvariantCulture);

    private static bool TryTime(string text, out TimeOnly time) =>
        TimeOnly.TryParseExact(text.Trim(), ["H:mm", "HH:mm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out time);

    private void SetEnd(DateTime end)
    {
        EndDay.SelectedDate = end.Date;
        EndTime.Text = Clock(end);
    }

    private void MoveStart()
    {
        ClearValidation();
        SetZone();
        if (StartDay.SelectedDate is not DateTime startDay || EndDay.SelectedDate is not DateTime endDay)
            return;
        if (AllDay.IsChecked == true)
        {
            var days = Math.Max(0, (endDay - previousStart.Date).Days);
            EndDay.SelectedDate = startDay.AddDays(Math.Min(days, (DateTime.MaxValue.Date - startDay).Days));
            previousStart = startDay + previousStart.TimeOfDay;
            return;
        }
        if (!TryTime(StartTime.Text, out var from) || !TryTime(EndTime.Text, out var to)) return;
        var start = startDay.Date + from.ToTimeSpan();
        if (start == previousStart) return;
        var duration = endDay.Date + to.ToTimeSpan() - previousStart;
        previousStart = start;
        if (duration <= TimeSpan.Zero) duration = TimeSpan.FromHours(1);
        if (duration <= DateTime.MaxValue - start) SetEnd(start + duration);
    }

    private void SetZone()
    {
        var day = StartDay.SelectedDate ?? DateTime.Today;
        var start = TryTime(StartTime.Text, out var time) ? day.Date + time.ToTimeSpan() : day;
        Zone.Text = AllDay.IsChecked == true ? "End date included" : $"Local time · UTC{start:zzz}";
    }

    private void AllDayChanged(object sender, RoutedEventArgs e)
    {
        ClearValidation();
        SetZone();
        if (previousStart.Date == DateTime.MaxValue.Date) return;
        if (AllDay.IsChecked == true && EndDay.SelectedDate == previousStart.Date.AddDays(1) &&
            TryTime(EndTime.Text, out var end) && end.ToTimeSpan() <= previousStart.TimeOfDay)
            EndDay.SelectedDate = previousStart.Date;
        else if (AllDay.IsChecked != true && EndDay.SelectedDate == previousStart.Date &&
                 TryTime(EndTime.Text, out var until) && until.ToTimeSpan() <= previousStart.TimeOfDay)
            EndDay.SelectedDate = previousStart.Date.AddDays(1);
    }

    private CalendarEntry? ReadEvent()
    {
        var title = EventTitle.Text.Trim();
        if (title.Length == 0)
        {
            ShowMessage("Enter an event title.");
            EventTitle.Focus();
            return null;
        }
        if (Destination.SelectedItem is not CalendarSource { CanWrite: true } source)
        {
            ShowMessage("Choose a calendar you can add events to.");
            return null;
        }
        if (StartDay.SelectedDate is not DateTime start || EndDay.SelectedDate is not DateTime end)
        {
            ShowMessage("Choose a start and end date.");
            return null;
        }
        bool allDay = AllDay.IsChecked == true;
        if (allDay)
        {
            // Notion uses an exclusive end for all-day events.
            if (end.Date == DateTime.MaxValue.Date)
            {
                ShowMessage("Choose an earlier end date.");
                return null;
            }
            end = end.Date.AddDays(1);
        }
        else
        {
            if (!TryTime(StartTime.Text, out var from) || !TryTime(EndTime.Text, out var to))
            {
                ShowMessage("Choose times or enter them in 24-hour format, like 14:30.");
                return null;
            }
            start = start.Date + from.ToTimeSpan();
            end = end.Date + to.ToTimeSpan();
            if (TimeZoneInfo.Local.IsInvalidTime(start) || TimeZoneInfo.Local.IsInvalidTime(end))
            {
                ShowMessage("That time falls in a daylight saving gap. Choose another time.");
                return null;
            }
        }
        if (end <= start)
        {
            ShowMessage(allDay ? "End date must be on or after the start date." : "End time must be after the start. For overnight events, change the end date.");
            return null;
        }
        return new CalendarEntry(source, title, start, end, allDay);
    }

    private async void Save(object sender, RoutedEventArgs e)
    {
        if (saving || ReadEvent() is not { } item) return;
        saving = true;
        Fields.IsEnabled = Cancel.IsEnabled = AddEvent.IsEnabled = false;
        ShowMessage("Adding event…");
        try
        {
            Confirmed = await client.CreateEventAsync(item, CancellationToken.None);
            Submitted = item;
        }
        catch (NotionException ex) { ShowMessage(ex.Message); }
        catch (Exception ex) when (ex is OperationCanceledException or HttpRequestException or IOException or
            JsonException or InvalidOperationException or KeyNotFoundException or FormatException or Win32Exception)
        {
            ShowMessage(CalendarClient.Unconfirmed);
        }
        finally
        {
            saving = false;
            Fields.IsEnabled = Cancel.IsEnabled = AddEvent.IsEnabled = true;
        }
        if (Submitted != null) DialogResult = true;
    }

    private void ClearValidation()
    {
        if (!saving && Feedback.Text != CalendarClient.Unconfirmed)
            Feedback.Visibility = Visibility.Collapsed;
    }

    private void ShowMessage(string text)
    {
        Feedback.Text = text;
        Feedback.Visibility = Visibility.Visible;
    }
}
