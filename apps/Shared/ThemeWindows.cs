using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;

/// <summary>Gives the windows the colours of <see cref="Themes"/>, and lets the user choose one.</summary>
internal static class ThemeWindows
{
    private static readonly Dictionary<string, ThemeVariant> Variants = Themes.All.ToDictionary(t => t.Id, t => t.Id switch
    {
        "light" => ThemeVariant.Light,
        "dark" => ThemeVariant.Dark,
        _ => new ThemeVariant(t.Id, t.Dark ? ThemeVariant.Dark : ThemeVariant.Light),
    });

    /// <summary>Once, when the application has loaded its styles.</summary>
    public static void Register(Application app)
    {
        foreach (var theme in Themes.All) app.Resources.ThemeDictionaries[Variants[theme.Id]] = Brushes(theme);
        Apply(app, Themes.Load());
    }

    public static void Apply(Application app, string id) =>
        app.RequestedThemeVariant = Variants.GetValueOrDefault(id, ThemeVariant.Default);

    private static ResourceDictionary Brushes(Theme theme)
    {
        var colours = new ResourceDictionary();
        void Set(string colour, params string[] keys)
        {
            foreach (var key in keys) colours[key] = new SolidColorBrush(Color.Parse(colour));
        }

        Set(theme.Ground, "GroundBrush");
        Set(theme.Surface, "SurfaceBrush", "ButtonBackground", "ButtonBackgroundPointerOver", "ButtonBackgroundDisabled",
            "ToggleButtonBackground", "ToggleButtonBackgroundPointerOver", "ComboBoxBackground",
            "ComboBoxBackgroundPointerOver", "ComboBoxBackgroundPressed", "ComboBoxBackgroundUnfocused",
            "ComboBoxDropDownBackground", "TextControlBackground", "TextControlBackgroundPointerOver",
            "TextControlBackgroundFocused", "FlyoutPresenterBackground");
        Set(theme.Ink, "InkBrush");
        Set(theme.Muted, "MutedBrush", "ButtonForegroundDisabled");
        Set(theme.Line, "LineBrush", "ButtonBackgroundPressed", "ButtonBorderBrush", "ButtonBorderBrushDisabled",
            "ToggleButtonBackgroundPressed", "ToggleButtonBorderBrush", "ComboBoxBorderBrush", "TextControlBorderBrush");
        Set(theme.Accent, "RingBrush", "ButtonBorderBrushPointerOver", "ButtonBorderBrushPressed",
            "ToggleButtonBorderBrushPointerOver", "ToggleButtonBorderBrushPressed", "ComboBoxBorderBrushPointerOver",
            "ComboBoxBorderBrushPressed", "ToggleButtonBackgroundChecked", "TextControlBorderBrushFocused");
        Set(theme.AccentHover, "ToggleButtonBackgroundCheckedPointerOver", "ToggleButtonBackgroundCheckedPressed");
        Set(theme.OnAccent, "AccentButtonForeground", "AccentButtonForegroundPointerOver",
            "AccentButtonForegroundPressed", "ToggleButtonForegroundChecked",
            "ToggleButtonForegroundCheckedPointerOver", "ToggleButtonForegroundCheckedPressed");
        Set(theme.Error, "ErrorBrush");
        Set(theme.Folder, "FolderBrush");
        // What Fluent draws in the accent without a key of the control, the progress bar among it.
        Set(theme.Accent, "SystemControlHighlightAccentBrush");

        // Fluent keeps its own accent in a variant of our own: name what is drawn in it.
        foreach (var state in new[] { "", "PointerOver", "Pressed" })
        {
            var fill = state.Length == 0 ? theme.Accent : theme.AccentHover;
            Set(fill, "AccentButtonBackground" + state, "SliderTrackValueFill" + state, "SliderThumbBackground" + state,
                "CheckBoxCheckBackgroundFillChecked" + state, "CheckBoxCheckBackgroundStrokeChecked" + state);
            Set(theme.OnAccent, "CheckBoxCheckGlyphForegroundChecked" + state);
        }

        if (theme.Glass) Shine(theme, colours);

        // Selected rows of lists and drop-downs: a tint that leaves the text readable.
        var tint = Color.Parse(theme.Accent);
        foreach (var key in new[] { "SystemControlHighlightListAccentLowBrush", "SystemControlHighlightListAccentMediumBrush",
            "SystemControlHighlightListAccentHighBrush", "ComboBoxItemBackgroundSelected",
            "ComboBoxItemBackgroundSelectedPointerOver", "ComboBoxItemBackgroundSelectedPressed" })
            colours[key] = new SolidColorBrush(tint, 0.25);

        // And what else asks for the accent colour itself.
        foreach (var shade in new[] { "", "Dark1", "Dark2", "Dark3", "Light1", "Light2", "Light3" })
            colours["SystemAccentColor" + shade] = Color.Parse(shade.Length == 0 ? theme.Accent : theme.AccentHover);
        colours["SystemRegionColor"] = Color.Parse(theme.Ground);
        return colours;
    }

    // Glass in the windows: gradients in opaque colours. Seeing through to the desktop would depend on the system,
    // and how readable text is over it could not be told.
    private static void Shine(Theme theme, ResourceDictionary colours)
    {
        LinearGradientBrush Down(string top, string bottom, double end = 0.6) => new()
        {
            StartPoint = new(0, 0, RelativeUnit.Relative),
            EndPoint = new(0, 1, RelativeUnit.Relative),
            GradientStops = { new(Color.Parse(top), 0), new(Color.Parse(bottom), end) },
        };
        void Replace(string was, IBrush with)
        {
            var old = Color.Parse(was);
            foreach (var key in colours.Keys.ToList())
                if (colours[key] is SolidColorBrush { Opacity: 1 } brush && brush.Color == old
                    && key is string name && (name.Contains("Background", StringComparison.Ordinal)
                        || name.Contains("Fill", StringComparison.Ordinal) || name == "SurfaceBrush"))
                    colours[key] = with;
        }

        // Drop-downs and flyouts lie over text: they stay one plain colour.
        var (dropDown, flyout) = (colours["ComboBoxDropDownBackground"], colours["FlyoutPresenterBackground"]);
        Replace(theme.Surface, Down(Themes.Mix(theme.Surface, "#FFFFFF", theme.Sheen), theme.Surface));
        Replace(theme.Accent, Down(Themes.Mix(theme.Accent, "#FFFFFF", Themes.AccentSheen), theme.Accent));
        (colours["ComboBoxDropDownBackground"], colours["FlyoutPresenterBackground"]) = (dropDown, flyout);

        // A highlight along the upper edge.
        var edge = Down(Themes.Mix(theme.Line, "#FFFFFF", 0.45), theme.Line, 0.4);
        foreach (var key in new[] { "ButtonBorderBrush", "ToggleButtonBorderBrush", "ComboBoxBorderBrush",
            "TextControlBorderBrush" })
            colours[key] = edge;

        colours["GroundBrush"] = new LinearGradientBrush
        {
            StartPoint = new(0, 0, RelativeUnit.Relative),
            EndPoint = new(1, 1, RelativeUnit.Relative),
            GradientStops =
            {
                new(Color.Parse(Themes.Mix(theme.Ground, theme.Accent, Themes.Glow)), 0),
                new(Color.Parse(theme.Ground), 0.5),
                new(Color.Parse(Themes.Mix(theme.Ground, theme.Folder, Themes.Glow)), 1),
            },
        };
    }

    /// <summary>A list of the themes, standing on the saved one.</summary>
    public static ComboBox Picker(Func<string, string>? translate = null)
    {
        translate ??= text => text;
        string[] ids = [Themes.System, .. Themes.All.Select(t => t.Id)];
        var picker = new ComboBox
        {
            ItemsSource = (string[])[translate("As the system"), .. Themes.All.Select(t => translate(t.Name))],
            SelectedIndex = Math.Max(0, Array.IndexOf(ids, Themes.Load())),
            MinWidth = 200,
            Tag = ids,
        };
        AutomationProperties.SetName(picker, translate("Theme"));
        return picker;
    }

    /// <summary>Saves and shows the choice of a <see cref="Picker"/>. Returns why it could not be saved.</summary>
    public static string? Keep(ComboBox picker)
    {
        var id = ((string[])picker.Tag!)[Math.Max(0, picker.SelectedIndex)];
        if (Themes.Save(id) is { } error) return error;
        Apply(Application.Current!, id);
        return null;
    }

    /// <summary>The settings of a window that has no others.</summary>
    public static Task ShowSettings(Window owner)
    {
        var picker = Picker(L.T);
        var languages = new ComboBox
        {
            ItemsSource = L.All.Select(l => l.Name).ToList(),
            SelectedIndex = Math.Max(0, L.All.ToList().FindIndex(l => l.Id == L.Saved())),
            MinWidth = 200,
        };
        AutomationProperties.SetName(languages, L.T("Language"));
        var error = new TextBlock { TextWrapping = TextWrapping.Wrap };
        error.Bind(TextBlock.ForegroundProperty, error.GetResourceObservable("ErrorBrush"));
        AutomationProperties.SetLiveSetting(error, AutomationLiveSetting.Polite);
        var save = new Button { Content = L.T("Save"), IsDefault = true };
        save.Classes.Add("accent");
        var cancel = new Button { Content = L.T("Cancel"), IsCancel = true };
        var window = new Window
        {
            Title = L.T("Settings"),
            Icon = owner.Icon,
            Width = 360,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel
            {
                Margin = new(24),
                Spacing = 12,
                Children =
                {
                    new TextBlock { Text = L.T("Theme") },
                    picker,
                    new TextBlock { Text = L.T("Language (applies after a restart)"), TextWrapping = TextWrapping.Wrap },
                    languages,
                    error,
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Spacing = 12,
                        HorizontalAlignment = HorizontalAlignment.Right,
                        Children = { save, cancel },
                    },
                },
            },
        };
        save.Click += (_, _) =>
        {
            var chosen = L.All[Math.Max(0, languages.SelectedIndex)].Id;
            if ((Keep(picker) ?? (chosen == L.Saved() ? null : L.Save(chosen))) is { } problem) error.Text = problem;
            else window.Close();
        };
        cancel.Click += (_, _) => window.Close();
        return window.ShowDialog(owner);
    }
}
