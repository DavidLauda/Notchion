using System.ComponentModel;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;

namespace Notchion;

public partial class ConnectionWindow : Window
{
    private readonly NotionSettings? current;
    private readonly CancellationTokenSource lifetime = new();
    private Guid databaseId;
    private NotionProperty? titleColumn;
    private bool loadingSources;

    internal NotionSettings? SavedSettings { get; private set; }
    internal NotchTask[] InitialTasks { get; private set; } = [];
    internal NotionStatus[] InitialStatuses { get; private set; } = [];
    internal DateTime InitialDate { get; private set; }

    internal ConnectionWindow(NotionSettings? settings, string? databaseLink)
    {
        current = settings;
        InitializeComponent();
        Disconnect.Visibility = settings is null ? Visibility.Collapsed : Visibility.Visible;
        Database.Text = settings is null ? databaseLink ?? "" : $"https://www.notion.so/{settings.DatabaseId.Replace("-", "")}";
        Token.Password = settings?.Token ?? "";
        MaxHeight = Math.Max(280, SystemParameters.WorkArea.Height - 36);
        Closed += (_, _) =>
        {
            lifetime.Cancel();
            lifetime.Dispose();
            Token.Clear();
        };
    }

    private void CredentialsChanged(object sender, RoutedEventArgs e)
    {
        if (Mapping is null || Save is null || Message is null)
            return;
        Mapping.Visibility = Visibility.Collapsed;
        Save.IsEnabled = false;
        Message.Text = "";
    }

    private async void LoadSourceClicked(object sender, RoutedEventArgs e)
    {
        if (!NotionClient.TryGetDatabaseId(Database.Text.Trim(), out databaseId) || string.IsNullOrWhiteSpace(Token.Password))
        {
            Message.Text = "Enter the source database link and the integration token.";
            return;
        }

        await RunAsync("Loading the database…", async cancel =>
        {
            Mapping.Visibility = Visibility.Collapsed;
            var client = new NotionClient(Token.Password.Trim());
            var sources = await client.GetSourcesAsync(databaseId, cancel);
            cancel.ThrowIfCancellationRequested();
            loadingSources = true;
            Source.ItemsSource = sources;
            Source.SelectedItem = sources.FirstOrDefault(source => source.Id == current?.DataSourceId) ?? sources[0];
            loadingSources = false;
            Mapping.Visibility = Visibility.Visible;
            await LoadPropertiesAsync(client, cancel);
        });
    }

    private async void SourceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!loadingSources && Source.SelectedItem is NotionDataSource)
            await RunAsync("Loading columns…", cancel => LoadPropertiesAsync(new NotionClient(Token.Password.Trim()), cancel));
    }

    private async Task LoadPropertiesAsync(NotionClient client, CancellationToken cancel)
    {
        titleColumn = null;
        Due.ItemsSource = null;
        Completion.ItemsSource = null;

        var source = (NotionDataSource)Source.SelectedItem;
        var properties = await client.GetPropertiesAsync(source.Id, cancel);
        cancel.ThrowIfCancellationRequested();
        titleColumn = properties.FirstOrDefault(property => property.Type == "title");
        var dates = properties.Where(property => property.Type == "date").ToArray();
        var completionColumns = properties.Where(property => property.Type is "status" or "checkbox").ToArray();
        Due.ItemsSource = dates;
        Due.SelectedItem = dates.FirstOrDefault(column => column.Id == current?.DuePropertyId) ??
            dates.FirstOrDefault(column => column.Name.StartsWith("Due", StringComparison.OrdinalIgnoreCase)) ??
            dates.FirstOrDefault();
        Completion.ItemsSource = completionColumns;
        Completion.SelectedItem = completionColumns.FirstOrDefault(column => column.Id == current?.CompletionPropertyId) ??
            completionColumns.FirstOrDefault(column => column.Type == "status") ?? completionColumns.FirstOrDefault();
        Message.Text = dates.Length == 0 || completionColumns.Length == 0
            ? "This source needs a Date column and a Status or Checkbox column." : "";
    }

    private void CompletionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Completion.SelectedItem is NotionProperty { Type: "status" } column)
        {
            Statuses.Visibility = Visibility.Visible;
            Done.ItemsSource = column.Options;
            Reopen.ItemsSource = column.Options;
            Done.SelectedItem = column.Options.FirstOrDefault(status => status.Id == current?.DoneStatusId) ??
                column.Options.FirstOrDefault(status => status.Name.Equals("Done", StringComparison.OrdinalIgnoreCase)) ??
                column.Options.FirstOrDefault(status => status.Group.Equals("Complete", StringComparison.OrdinalIgnoreCase));
            Reopen.SelectedItem = column.Options.FirstOrDefault(status => status.Id == current?.ReopenStatusId) ??
                column.Options.FirstOrDefault(status => status.Group.Equals("To-do", StringComparison.OrdinalIgnoreCase)) ??
                column.Options.FirstOrDefault(status => status != Done.SelectedItem as NotionStatus);
        }
        else
        {
            Statuses.Visibility = Visibility.Collapsed;
            Done.ItemsSource = null;
            Reopen.ItemsSource = null;
        }
    }

    private async void SaveClicked(object sender, RoutedEventArgs e)
    {
        if (Source.SelectedItem is not NotionDataSource source || titleColumn is null ||
            Due.SelectedItem is not NotionProperty due || Completion.SelectedItem is not NotionProperty completion)
        {
            Message.Text = "Select the due date and completion columns.";
            return;
        }

        string? done = (Done.SelectedItem as NotionStatus)?.Id;
        string? reopen = (Reopen.SelectedItem as NotionStatus)?.Id;
        if (completion.Type == "status" && (done is null || reopen is null || done == reopen))
        {
            Message.Text = "Choose different statuses for completing and reopening a task.";
            return;
        }

        var settings = new NotionSettings(Token.Password.Trim(), databaseId.ToString(), source.Id, titleColumn.Id,
            due.Id, completion.Id, completion.Type, done, reopen, current?.DateFilter);
        await RunAsync("Checking access to your tasks…", async cancel =>
        {
            InitialDate = DateTime.Today;
            InitialStatuses = completion.Options;
            InitialTasks = await new NotionClient(settings.Token).GetTasksAsync(settings, InitialDate, cancel, InitialStatuses);
            cancel.ThrowIfCancellationRequested();
            CredentialStore.Save(settings);
            SavedSettings = settings;
            DialogResult = true;
        });
    }

    private async void DisconnectClicked(object sender, RoutedEventArgs e)
    {
        await RunAsync("Disconnecting…", _ =>
        {
            CredentialStore.Clear();
            DialogResult = true;
            return Task.CompletedTask;
        });
    }

    private async Task RunAsync(string message, Func<CancellationToken, Task> operation)
    {
        var cancel = lifetime.Token;
        Inputs.IsEnabled = Mapping.IsEnabled = Disconnect.IsEnabled = Save.IsEnabled = false;
        Message.Text = message;
        try
        {
            await operation(cancel);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        catch (NotionException error)
        {
            Message.Text = error.Message;
        }
        catch (Win32Exception)
        {
            Message.Text = "Windows Credential Manager couldn’t update the saved connection.";
        }
        catch (Exception error) when (error is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            Message.Text = "Couldn’t load the database settings. Check the link and try again.";
        }
        finally
        {
            if (!cancel.IsCancellationRequested)
            {
                Inputs.IsEnabled = Mapping.IsEnabled = Disconnect.IsEnabled = true;
                Save.IsEnabled = Mapping.Visibility == Visibility.Visible && titleColumn is not null &&
                    Due.Items.Count > 0 && Completion.Items.Count > 0;
            }
        }
    }
}
