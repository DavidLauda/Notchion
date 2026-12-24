using System.IO;
using System.Windows;
using System.Windows.Media;

namespace Notchion;

internal sealed record BoardFont(string Name, FontFamily Family)
{
    private static readonly string Folder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Notchion");
    private static readonly string FilePath = Path.Combine(Folder, "font.txt");

    private static readonly BoardFont Mono = new("Mono",
        new FontFamily("iA Writer Mono S, iA Writer Mono, Cascadia Mono, Consolas"));

    public static IReadOnlyList<BoardFont> Choices { get; } =
    [
        new("Default", (FontFamily)Application.Current.FindResource("UiFont")),
        new("Serif", new FontFamily("Georgia, Cambria, Times New Roman")),
        Mono
    ];

    public static BoardFont Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var name = File.ReadAllText(FilePath).Trim();
                return Choices.FirstOrDefault(font => font.Name == name) ?? Mono;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        return Mono;
    }

    public void Save()
    {
        Directory.CreateDirectory(Folder);
        File.WriteAllText(FilePath, Name);
    }
}
