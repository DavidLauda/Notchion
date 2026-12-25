using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;

namespace Notchion;

public partial class QuickNoteWindow : Window
{
    private sealed record Target(string TaskDatabase, string Database, string Source, string Name);
    private static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Notchion");
    private static readonly string FileName = Path.Combine(Folder, "notes.json");
    private readonly NotionSettings settings;
    private Target? target;
    private bool saving;

    internal QuickNoteWindow(NotionSettings settings)
    {
        this.settings = settings;
        InitializeComponent();
        try
        {
            if (File.Exists(FileName)) target = JsonSerializer.Deserialize<Target>(File.ReadAllText(FileName));
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }
        if (target != null && Guid.TryParse(target.TaskDatabase, out var db) && db == Guid.Parse(settings.DatabaseId))
        {
            Destination.Text = target.Name;
            Database.Text = "https://www.notion.so/" + target.Database.Replace("-", "");
        }
        else
        {
            target = null;
            Setup.Visibility = Visibility.Visible;
            Change.Visibility = Visibility.Collapsed;
        }
        Loaded += (_, _) => Draft.Focus();
        Closing += (_, e) => e.Cancel = saving;
    }

    private void ChangeDestination(object sender, RoutedEventArgs e)
    {
        Setup.Visibility = Visibility.Visible;
        Database.Focus();
        Database.SelectAll();
    }

    private void NoteKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || Keyboard.Modifiers != ModifierKeys.None || !Draft.IsKeyboardFocusWithin) return;
        e.Handled = true;
        SaveNote(this, e);
    }

    private async void SaveNote(object sender, RoutedEventArgs e)
    {
        if (saving) return;
        if (string.IsNullOrWhiteSpace(Draft.Text)) { Draft.Focus(); return; }
        saving = true;
        Save.IsEnabled = Cancel.IsEnabled = Change.IsEnabled = Database.IsEnabled = false;
        Draft.IsReadOnly = true;
        Feedback.Visibility = Visibility.Visible;
        Feedback.Text = "Saving note…";
        bool complete = false;
        try
        {
            var client = new NotionClient(settings.Token);
            if (Setup.IsVisible)
            {
                if (!NotionClient.TryGetDatabaseId(Database.Text.Trim(), out var id))
                    throw new NotionException("Enter the URL of the Notes database.");
                var sources = await client.GetSourcesAsync(id, CancellationToken.None);
                if (sources.Length != 1)
                    throw new NotionException("Choose a source database with one data source.");
                var chosen = new Target(settings.DatabaseId, id.ToString(), sources[0].Id, sources[0].Name);
                Directory.CreateDirectory(Folder);
                File.WriteAllText(FileName, JsonSerializer.Serialize(chosen));
                target = chosen;
                Setup.Visibility = Visibility.Collapsed;
                Change.Visibility = Visibility.Visible;
                Destination.Text = chosen.Name;
            }
            await client.CreateNoteAsync(target!.Source, Draft.Text, CancellationToken.None);
            complete = true;
        }
        catch (NotionException ex) { Feedback.Text = ex.Message; }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException or FormatException
            or IOException or UnauthorizedAccessException)
        {
            Feedback.Text = "Couldn’t confirm the save. Check your Notes database before trying again.";
        }
        finally
        {
            saving = false;
            Draft.IsReadOnly = false;
            Save.IsEnabled = Cancel.IsEnabled = Change.IsEnabled = Database.IsEnabled = true;
        }
        if (complete) DialogResult = true;
    }
}
