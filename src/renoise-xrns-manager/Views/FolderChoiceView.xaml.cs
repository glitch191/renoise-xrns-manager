using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using RenoiseXrnsManager.Data;

namespace RenoiseXrnsManager.Views;

/// <summary>Asks for the music folder at the first launch.</summary>
public partial class FolderChoiceView : UserControl
{
    private readonly Action<string> _chosen;

    public FolderChoiceView(Action<string> chosen)
    {
        InitializeComponent();
        _chosen = chosen;
        FolderBox.Text = Directory.Exists(Settings.DefaultMusicFolder) ? Settings.DefaultMusicFolder : "";
    }

    public Button DefaultButton => UseButton;

    private void OnUse(object sender, RoutedEventArgs e)
    {
        var folder = FolderBox.Text.Trim().Trim('"');
        var valid = Path.IsPathFullyQualified(folder) && Directory.Exists(folder);
        Problem.Text = folder.Length == 0 ? "Enter a folder or use Browse." : $"This folder does not exist: {folder}. Check the path or use Browse.";
        Problem.Visibility = valid ? Visibility.Collapsed : Visibility.Visible;
        if (valid) _chosen(folder);
    }

    private void OnBrowse(object sender, RoutedEventArgs e)
    {
        if (Browse(FolderBox.Text, false) is [var folder]) FolderBox.Text = folder;
    }

    /// <summary>Opens the Windows folder dialog. Returns nothing when it is canceled.</summary>
    public static string[] Browse(string? start, bool several)
    {
        var dialog = new OpenFolderDialog { Title = several ? "Choose one or more music folders" : "Choose the music folder", Multiselect = several };
        if (Directory.Exists(start)) dialog.InitialDirectory = start;
        return dialog.ShowDialog(Application.Current.MainWindow) == true ? dialog.FolderNames : [];
    }
}
