using System.ComponentModel;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;

namespace Notchion;

public partial class MainWindow
{
    private readonly DispatcherTimer notionRefresh = new() { Interval = TimeSpan.FromMinutes(1) };
    private readonly CancellationTokenSource lifetime = new();
    private readonly Dictionary<string, string> previousStatuses = new();
    private NotionSettings? notion;
    private DateTime lastRefreshDate;
    private bool notionBusy, configuring;

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (desktop.IsEnabled)
            return;
        desktop.Start();
        notionRefresh.Tick += async (_, _) => await RefreshNotionAsync();
        try
        {
            ApplyConnection(CredentialStore.Load());
        }
        catch (Exception error) when (error is Win32Exception or JsonException)
        {
            SetFeedback("Couldn’t open the saved Notion connection. Connect again in settings.");
        }

        if (notion is not null)
        {
            SetTasks(DateTime.Today, []);
            await RefreshNotionAsync();
        }
        else if (Environment.GetCommandLineArgs().Contains("--connect"))
        {
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            if (!IsLoaded)
                return;
            Activate();
            SetExpanded(true);
            OpenConnection();
        }
    }

    private async void RefreshClicked(object sender, RoutedEventArgs e) => await RefreshNotionAsync();

    private async Task RefreshNotionAsync()
    {
        if (notion is not { } settings || notionBusy || configuring)
            return;
        var cancel = lifetime.Token;
        DateTime today = lastRefreshDate = DateTime.Today;
        SetNotionBusy(true);
        if (displayedDate != today)
            SetTasks(today, []);
        try
        {
            var rows = await new NotionClient(settings.Token).GetTasksAsync(settings, today, cancel);
            cancel.ThrowIfCancellationRequested();
            SetTasks(today, rows);
            SetFeedback("");
        }
        catch (NotionException error)
        {
            SetFeedback(error.Message);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        catch (Exception error) when (IsInvalidResponse(error))
        {
            SetFeedback("Couldn’t read tasks. Check your database columns in connection settings.");
        }
        finally
        {
            if (!cancel.IsCancellationRequested)
                SetNotionBusy(false);
        }
    }

    private async void TaskClicked(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { DataContext: NotchTask task } checkbox)
            return;
        bool done = checkbox.IsChecked == true;
        if (done == task.Done)
            return;
        int index = Array.IndexOf(tasks, task);
        if (index < 0 || notionBusy || configuring)
        {
            checkbox.SetCurrentValue(ToggleButton.IsCheckedProperty, task.Done);
            return;
        }
        if (notion is null || task.PageId is not { } pageId)
        {
            tasks[index] = task with { Done = done };
            // Keep the row binding current for the next click while preserving focus.
            checkbox.DataContext = tasks[index];
            UpdateProgress();
            return;
        }

        var settings = notion;
        var cancel = lifetime.Token;
        string? status = done ? settings.DoneStatusId :
            previousStatuses.GetValueOrDefault(pageId) ?? settings.ReopenStatusId;
        SetNotionBusy(true);
        SetFeedback("Saving to Notion…");
        try
        {
            await new NotionClient(settings.Token).UpdateCompletionAsync(settings, pageId, done, status, cancel);
            cancel.ThrowIfCancellationRequested();
            if (done && task.StatusId is not null)
                previousStatuses[pageId] = task.StatusId;
            else if (!done)
                previousStatuses.Remove(pageId);
            tasks[index] = task with { Done = done, StatusId = status };
            checkbox.DataContext = tasks[index];
            SetFeedback("");
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        catch (Exception error) when (error is NotionException || IsInvalidResponse(error))
        {
            checkbox.SetCurrentValue(ToggleButton.IsCheckedProperty, task.Done);
            SetFeedback("Couldn’t confirm the update. " + (error is NotionException
                ? error.Message : "Refresh to check the task’s status in Notion."));
        }
        finally
        {
            if (!cancel.IsCancellationRequested)
                SetNotionBusy(false);
        }
    }

    private async void ConnectClicked(object sender, RoutedEventArgs e)
    {
        if (configuring || notionBusy)
            return;
        if (notion is not { } settings)
        {
            OpenConnection();
            return;
        }

        var dialog = new TaskDisplayWindow(settings.EffectiveDateFilter) { Owner = this };
        configuring = true;
        try
        {
            dialog.ShowDialog();
        }
        finally
        {
            configuring = false;
            if (!Shell.IsMouseOver && Pin.IsChecked != true)
                dismiss.Start();
        }

        if (dialog.ManageConnection)
        {
            OpenConnection();
            return;
        }
        if (dialog.SelectedFilter is not { } filter || filter == settings.EffectiveDateFilter)
            return;

        var updated = settings with { DateFilter = filter };
        try
        {
            CredentialStore.Save(updated);
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException)
        {
            SetFeedback("Windows couldn’t save the task display settings.");
            return;
        }
        notion = updated;
        SetTasks(DateTime.Today, []);
        SetFeedback("");
        await RefreshNotionAsync();
    }

    private void OpenConnection()
    {
        if (configuring || notionBusy)
            return;
        configuring = true;
        try
        {
            var dialog = new ConnectionWindow(notion, GetDatabaseLink()) { Owner = this };
            if (dialog.ShowDialog() != true)
                return;
            ApplyConnection(dialog.SavedSettings);
            if (notion is null)
                LoadSamples();
            else
                SetTasks(dialog.InitialDate, dialog.InitialTasks);
            SetFeedback("");
        }
        finally
        {
            configuring = false;
            if (!Shell.IsMouseOver && Pin.IsChecked != true)
                dismiss.Start();
        }
    }

    private static string? GetDatabaseLink()
    {
        var args = Environment.GetCommandLineArgs();
        int option = Array.IndexOf(args, "--database");
        return option >= 0 && option + 1 < args.Length ? args[option + 1] : null;
    }

    private void ApplyConnection(NotionSettings? settings)
    {
        notion = settings;
        previousStatuses.Clear();
        SourceLabel.Text = notion is null ? "Sample tasks" : "Notion";
        ConnectLabel.Text = notion is null ? "Connect" : "Settings";
        Connect.ToolTip = notion is null ? "Connect to Notion" : "Task display and Notion settings";
        System.Windows.Automation.AutomationProperties.SetName(Connect, (string)Connect.ToolTip);
        Reset.Visibility = notion is null ? Visibility.Visible : Visibility.Collapsed;
        Refresh.Visibility = notion is null ? Visibility.Collapsed : Visibility.Visible;
        notionRefresh.IsEnabled = notion is not null;
    }

    private void SetTasks(DateTime date, NotchTask[] rows)
    {
        displayedDate = date;
        DateLabel.Text = date.ToString("ddd, MMM d");
        if (!tasks.SequenceEqual(rows))
        {
            tasks = rows;
            TaskList.ItemsSource = tasks;
        }
        UpdateProgress();
    }

    private void SetNotionBusy(bool busy)
    {
        notionBusy = busy;
        Connect.IsEnabled = Refresh.IsEnabled = TaskList.IsEnabled = !busy;
        UpdateProgress();
    }

    private void SetFeedback(string message)
    {
        Feedback.Text = message;
        Feedback.Visibility = message.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private static bool IsInvalidResponse(Exception error) =>
        error is JsonException or KeyNotFoundException or InvalidOperationException or FormatException;
}
