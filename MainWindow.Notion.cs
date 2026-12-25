using System.ComponentModel;
using System.IO;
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
    private NotionStatus[] statusOptions = [];
    private NotionSettings? notion;
    private DateTime lastRefreshDate;
    private bool notionBusy, configuring;
    private ContextMenu? statusMenu;

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (desktop.IsEnabled)
            return;
        desktop.Start();
        Agenda.Start();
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

    private async Task RefreshNotionAsync(string? createdPageId = null, bool edited = false)
    {
        if (notion is not { } settings || notionBusy || configuring || statusMenu is not null)
            return;
        var cancel = lifetime.Token;
        string saved = edited ? "Task updated." : "Task added to Notion.";
        DateTime today = lastRefreshDate = DateTime.Today;
        SetNotionBusy(true);
        if (displayedDate != today)
            SetTasks(today, []);
        try
        {
            var client = new NotionClient(settings.Token);
            statusOptions = await client.GetStatusOptionsAsync(settings, cancel);
            var rows = await client.GetTasksAsync(settings, today, cancel, statusOptions);
            cancel.ThrowIfCancellationRequested();
            SetTasks(today, rows);
            SetFeedback(createdPageId is null ? "" : rows.Any(row => row.PageId == createdPageId)
                ? saved : saved + " It’s outside your current view.");
        }
        catch (NotionException error)
        {
            SetFeedback(createdPageId is null ? error.Message : saved + " The list couldn’t refresh. " + error.Message);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        catch (Exception error) when (IsInvalidResponse(error))
        {
            SetFeedback((createdPageId is null ? "" : saved + " ") +
                "Couldn’t read tasks. Check your database columns in connection settings.");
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
        SetNotionBusy(true);
        SetFeedback("Saving to Notion…");
        try
        {
            await new NotionClient(settings.Token).UpdateCompletionAsync(settings, pageId, done, null, cancel);
            cancel.ThrowIfCancellationRequested();
            tasks[index] = task with { Done = done };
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

    private void StatusClicked(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: NotchTask task } button || !expanded || notionBusy || configuring)
            return;
        if (statusOptions.Length == 0)
        {
            SetFeedback("Refresh to load the available Notion statuses.");
            return;
        }
        CloseStatusMenu();
        var menu = new ContextMenu
        {
            PlacementTarget = button,
            Placement = PlacementMode.Custom,
            CustomPopupPlacementCallback = static (popup, row, _) =>
            [
                new(new Point(row.Width - popup.Width, row.Height + 3), PopupPrimaryAxis.Horizontal),
                new(new Point(row.Width - popup.Width, -popup.Height - 3), PopupPrimaryAxis.Horizontal)
            ],
            Style = (Style)FindResource("StatusMenu")
        };
        foreach (var option in statusOptions)
        {
            var item = new MenuItem
            {
                Header = option,
                HeaderTemplate = (DataTemplate)FindResource("StatusOption"),
                Style = (Style)FindResource("StatusMenuItem"),
                IsCheckable = true,
                IsChecked = task.StatusId == option.Id
            };
            System.Windows.Automation.AutomationProperties.SetName(item, option.Name);
            item.Click += async (_, _) =>
            {
                menu.IsOpen = false;
                await UpdateStatusAsync(task, option);
            };
            menu.Items.Add(item);
        }
        statusMenu = menu;
        dismiss.Stop();
        // ContextMenu captures mouse input in a separate window, including moves outside it.
        menu.PreviewMouseMove += (_, _) =>
        {
            if (PointerOverPanelOrMenu())
                dismiss.Stop();
            else if (Pin.IsChecked != true)
                dismiss.Start();
        };
        menu.Closed += (_, _) =>
        {
            if (statusMenu != menu)
                return;
            statusMenu = null;
            if (expanded && !Shell.IsMouseOver && Pin.IsChecked != true)
                dismiss.Start();
        };
        menu.IsOpen = true;
    }

    private void CloseStatusMenu()
    {
        if (statusMenu is not { } menu)
            return;
        statusMenu = null;
        menu.IsOpen = false;
    }

    private async Task UpdateStatusAsync(NotchTask task, NotionStatus option)
    {
        int index = Array.IndexOf(tasks, task);
        if (index < 0 || task.StatusId == option.Id || notionBusy ||
            notion is not { } settings || task.PageId is not { } pageId)
            return;
        var cancel = lifetime.Token;
        bool done = option.IsComplete || option.Id == settings.DoneStatusId;
        SetNotionBusy(true);
        SetFeedback("Saving status…");
        try
        {
            await new NotionClient(settings.Token).UpdateCompletionAsync(settings, pageId, done, option.Id, cancel);
            cancel.ThrowIfCancellationRequested();
            var updated = (NotchTask[])tasks.Clone();
            updated[index] = task with
            {
                Done = done, StatusId = option.Id, StatusName = option.Name, StatusColor = option.DisplayColor
            };
            SetTasks(displayedDate, updated);
            SetFeedback("");
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        catch (Exception error) when (error is NotionException || IsInvalidResponse(error))
        {
            SetFeedback("Couldn’t confirm the status change. " + (error is NotionException
                ? error.Message : "Refresh to check the task in Notion."));
        }
        finally
        {
            if (!cancel.IsCancellationRequested)
                SetNotionBusy(false);
        }
    }

    internal void ShowPanelDialog(Window dialog)
    {
        dialog.Owner = this;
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
    }

    private void NewTaskClicked(object sender, RoutedEventArgs e) => OpenTask(null);

    private void EditTaskClicked(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: NotchTask { Editable: true } task }) OpenTask(task);
    }

    private async void OpenTask(NotchTask? task)
    {
        if (configuring || notionBusy || notion is not { } settings)
            return;
        var dialog = new NewTaskWindow(settings, statusOptions, task);
        ShowPanelDialog(dialog);
        if (dialog.CreatedPageId is { } pageId)
        {
            Agenda.InvalidateWeek();
            await RefreshNotionAsync(pageId, task != null);
        }
    }

    private async void ConnectClicked(object sender, RoutedEventArgs e)
    {
        if (configuring || notionBusy)
            return;
        var dialog = new TaskDisplayWindow(notion?.EffectiveDateFilter, boardFont);
        dialog.Shortcut.Text = shortcutText;
        ShowPanelDialog(dialog);

        if (dialog.ManageConnection)
        {
            OpenConnection();
            return;
        }
        if (dialog.DialogResult != true)
            return;
        if (dialog.SelectedFont != boardFont)
        {
            try
            {
                dialog.SelectedFont.Save();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                SetFeedback("Windows couldn’t save the font. Your settings are unchanged.");
                return;
            }
            boardFont = dialog.SelectedFont;
            Application.Current.Resources["BoardFont"] = boardFont.Family;
            UpdatePanelHeight();
        }
        if (notion is not { } settings || dialog.SelectedFilter is not { } filter ||
            filter == settings.EffectiveDateFilter)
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
            statusOptions = dialog.InitialStatuses;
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
        statusOptions = [];
        Connect.ToolTip = "Task display and Notion settings";
        System.Windows.Automation.AutomationProperties.SetName(Connect, (string)Connect.ToolTip);
        Reset.Visibility = notion is null ? Visibility.Visible : Visibility.Collapsed;
        Refresh.Visibility = notion is null ? Visibility.Collapsed : Visibility.Visible;
        NewTask.Visibility = notion is null ? Visibility.Collapsed : Visibility.Visible;
        QuickNote.Visibility = NewTask.Visibility;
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
        UpdatePanelHeight();
    }

    private void SetNotionBusy(bool busy)
    {
        notionBusy = busy;
        Connect.IsEnabled = Refresh.IsEnabled = NewTask.IsEnabled = TaskList.IsEnabled = !busy;
        UpdateProgress();
    }

    private void SetFeedback(string message)
    {
        Feedback.Text = message;
        Feedback.Visibility = message.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        UpdatePanelHeight();
    }

    private static bool IsInvalidResponse(Exception error) =>
        error is JsonException or KeyNotFoundException or InvalidOperationException or FormatException;
}
