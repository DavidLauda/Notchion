using System.Text.Json;
using System.Windows;

namespace Notchion;

public partial class NewTaskWindow : Window
{
    private readonly NotionSettings settings;
    private bool saving;
    internal string? CreatedPageId { get; private set; }

    internal NewTaskWindow(NotionSettings settings, NotionStatus[] options)
    {
        this.settings = settings;
        InitializeComponent();
        Due.SelectedDate = DateTime.Today;
        if (options.Length > 0)
        {
            StatusFields.Visibility = Visibility.Visible;
            Status.ItemsSource = options;
            Status.SelectedItem = options.FirstOrDefault(option =>
                option.Group.Equals("To-do", StringComparison.OrdinalIgnoreCase)) ??
                options.FirstOrDefault(option => option.Id == settings.ReopenStatusId) ?? options[0];
        }
        Loaded += (_, _) => TaskName.Focus();
        Closing += (_, e) => e.Cancel = saving;
    }

    private void TodayClicked(object sender, RoutedEventArgs e) => Due.SelectedDate = DateTime.Today;
    private void TomorrowClicked(object sender, RoutedEventArgs e) => Due.SelectedDate = DateTime.Today.AddDays(1);
    private void ClearDateClicked(object sender, RoutedEventArgs e) => Due.SelectedDate = null;

    private async void AddClicked(object sender, RoutedEventArgs e)
    {
        if (saving)
            return;
        string name = TaskName.Text.Trim();
        if (name.Length == 0)
        {
            ShowMessage("Enter a task name.");
            TaskName.Focus();
            return;
        }
        DateOnly? dueDate = Due.SelectedDate is { } day ? DateOnly.FromDateTime(day) : null;

        saving = true;
        Fields.IsEnabled = Cancel.IsEnabled = AddTask.IsEnabled = false;
        ShowMessage("Adding the task to Notion…");
        try
        {
            CreatedPageId = await new NotionClient(settings.Token).CreateTaskAsync(settings, name, dueDate,
                (Status.SelectedItem as NotionStatus)?.Id, CancellationToken.None);
        }
        catch (NotionException error)
        {
            ShowMessage(error.Message);
        }
        catch (Exception error) when (error is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            ShowMessage("Couldn’t confirm the new task. Check Notion before trying again.");
        }
        finally
        {
            saving = false;
            Fields.IsEnabled = Cancel.IsEnabled = AddTask.IsEnabled = true;
        }
        if (CreatedPageId is not null)
            DialogResult = true;
    }

    private void ShowMessage(string message)
    {
        Feedback.Text = message;
        Feedback.Visibility = Visibility.Visible;
    }
}
