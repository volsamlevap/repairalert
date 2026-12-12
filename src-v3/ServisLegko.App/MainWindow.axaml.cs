using Avalonia;
using Avalonia.Controls;
using Avalonia.Styling;

namespace ServisLegko.V3.App;

public partial class MainWindow : Window
{
    private bool _dark;

    public MainWindow()
    {
        InitializeComponent();
        _dark = Application.Current?.RequestedThemeVariant == ThemeVariant.Dark;
    }

    private void OnThemeToggle(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        _dark = !_dark;
        if (Application.Current is { } app)
            app.RequestedThemeVariant = _dark ? ThemeVariant.Dark : ThemeVariant.Light;
        if (this.FindControl<Button>("ThemeButton") is { } button)
            button.Content = _dark ? "Светлая тема" : "Тёмная тема";
    }

    private void OnOpenChecklist(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        new ChecklistWindow("demo-16-pro", "iPhone 16 Pro", "Паша").Show(this);
    }
}
