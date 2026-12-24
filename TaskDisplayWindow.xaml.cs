using System.Windows;

namespace Notchion;

public partial class TaskDisplayWindow : Window
{
    private sealed record RangeOption(DueDateRange Range, string Label);

    internal NotionDateFilter? SelectedFilter { get; private set; }
    internal bool ManageConnection { get; private set; }

    internal TaskDisplayWindow(NotionDateFilter filter)
    {
        InitializeComponent();
        DateRange.ItemsSource = new[]
        {
            new RangeOption(DueDateRange.Today, "Today"),
            new RangeOption(DueDateRange.NextSevenDays, "Next 7 days (including today)"),
            new RangeOption(DueDateRange.NextThirtyDays, "Next 30 days (including today)"),
            new RangeOption(DueDateRange.Upcoming, "Today and all future dates"),
            new RangeOption(DueDateRange.None, "No tasks due today or later")
        };
        DateRange.SelectedValue = filter.Range;
        if (DateRange.SelectedIndex < 0)
            DateRange.SelectedIndex = 0;
        Overdue.IsChecked = filter.IncludeOverdue;
        Undated.IsChecked = filter.IncludeUndated;
        Loaded += (_, _) => DateRange.Focus();
    }

    private void ApplyClicked(object sender, RoutedEventArgs e)
    {
        if (DateRange.SelectedValue is not DueDateRange range)
            return;
        SelectedFilter = new NotionDateFilter(range, Overdue.IsChecked == true, Undated.IsChecked == true);
        DialogResult = true;
    }

    private void ConnectionClicked(object sender, RoutedEventArgs e)
    {
        ManageConnection = true;
        DialogResult = false;
    }
}
