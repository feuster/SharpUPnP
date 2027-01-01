using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Upnp.App.MediaPlayer.Services;

namespace Upnp.App.MediaPlayer.Views;

public sealed partial class SettingsWindow : Window
{
    private readonly ComboBox _theme = ThemeWindows.Picker(L.T);

    public SettingsWindow()
    {
        AvaloniaXamlLoader.Load(this);
        this.FindControl<Panel>("ThemeChoice")!.Children.Add(_theme);
        var language = this.FindControl<ComboBox>("LanguageChoice")!;
        language.ItemsSource = L.All.Select(l => l.Name).ToList();
        language.SelectedIndex = L.All.Select(l => l.Id).ToList().IndexOf(L.Saved());
        var slide = this.FindControl<ComboBox>("SlideChoice")!;
        slide.ItemsSource = Settings.SlideChoices;
        slide.SelectedItem = Settings.SlideSeconds;
        var hide = this.FindControl<ComboBox>("HideChoice")!;
        hide.ItemsSource = Settings.HideChoices;
        hide.SelectedItem = Settings.HideSeconds;
        var visualizer = this.FindControl<ComboBox>("VisualizerChoice")!;
        // In the order of Settings.Visualizers.
        visualizer.ItemsSource = new[] { L.T("Off"), L.T("Spectrum 3D"), L.T("Bars") };
        visualizer.SelectedIndex = Settings.Visualizers.ToList().IndexOf(Settings.Visualizer);
        this.FindControl<CheckBox>("ChapterBarChoice")!.IsChecked = Settings.ChapterBar;
    }

    public SettingsWindow(string name) : this() => this.FindControl<TextBox>("DeviceName")!.Text = name;

    private void OnSave(object? sender, RoutedEventArgs e)
    {
        var language = L.All[Math.Max(0, this.FindControl<ComboBox>("LanguageChoice")!.SelectedIndex)].Id;
        if ((Settings.SaveName(this.FindControl<TextBox>("DeviceName")!.Text) ?? L.Save(language)
            ?? ThemeWindows.Keep(_theme)
            ?? Settings.SaveSlideSeconds((int)this.FindControl<ComboBox>("SlideChoice")!.SelectedItem!)
            ?? Settings.SaveHideSeconds((int)this.FindControl<ComboBox>("HideChoice")!.SelectedItem!)
            ?? Settings.SaveVisualizer(
                Settings.Visualizers[Math.Max(0, this.FindControl<ComboBox>("VisualizerChoice")!.SelectedIndex)])
            ?? Settings.SaveChapterBar(this.FindControl<CheckBox>("ChapterBarChoice")!.IsChecked == true)) is { } error)
            this.FindControl<TextBlock>("Error")!.Text = error;
        else Close();
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close();
}
