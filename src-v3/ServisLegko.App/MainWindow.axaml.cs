using Avalonia;
using Avalonia.Controls;
using Avalonia.Styling;
using ServisLegko.V3.Core.Application;
using ServisLegko.V3.Core.Domain;

namespace ServisLegko.V3.App;

public partial class MainWindow : Window
{
    private bool _dark;
    private bool _managerRole;
    private readonly LegacyRequestRepository _requests = new();
    private IReadOnlyList<ServiceRequest> _loadedRequests = Array.Empty<ServiceRequest>();
    private ServiceRequest? _selectedRequest;

    public MainWindow()
    {
        InitializeComponent();
        _dark = Application.Current?.RequestedThemeVariant == ThemeVariant.Dark;
        ReloadRequests();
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
        if (_selectedRequest is not { } request) return;
        new ChecklistWindow(request.Id, request.DeviceModel, _managerRole ? "Менеджер" : "Мастер",
            request.AccessCode, request.RemotePeerId).Show(this);
    }

    private void OnRoleToggle(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        _managerRole = !_managerRole;
        ReloadRequests();
    }

    private void ReloadRequests()
    {
        var selectedId = _selectedRequest?.Id;
        _loadedRequests = _managerRole ? _requests.LoadManagerRequests() : _requests.LoadMasterRequests();
        _selectedRequest = _loadedRequests.FirstOrDefault(request => request.Id == selectedId) ?? _loadedRequests.FirstOrDefault();
        FindControl<Button>("RoleButton")!.Content = _managerRole ? "Роль · менеджер" : "Роль · мастер";
        FindControl<TextBlock>("RequestCount")!.Text = _loadedRequests.Count.ToString();

        var list = FindControl<StackPanel>("RequestList")!;
        var empty = FindControl<TextBlock>("NoRequestsText")!;
        list.Children.Clear();
        empty.IsVisible = _loadedRequests.Count == 0;
        if (empty.IsVisible) list.Children.Add(empty);

        foreach (var request in _loadedRequests)
        {
            var isSelected = request.Id == _selectedRequest?.Id;
            var button = new Button
            {
                Padding = new Thickness(10),
                HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
                Content = new StackPanel
                {
                    Spacing = 3,
                    Children =
                    {
                        new TextBlock { Text = DisplayTitle(request), FontWeight = Avalonia.Media.FontWeight.SemiBold, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
                        new TextBlock { Text = $"{request.CustomerName} · {StatusTitle(request.Status)}", FontSize = 11, Classes = { "muted" }, TextWrapping = Avalonia.Media.TextWrapping.Wrap }
                    }
                }
            };
            if (isSelected) button.Classes.Add("request-selected");
            button.Click += (_, _) => SelectRequest(request);
            list.Children.Add(button);
        }

        if (_selectedRequest is { } selected) UpdateDetails(selected);
        else ClearDetails();
    }

    private void SelectRequest(ServiceRequest request)
    {
        _selectedRequest = request;
        ReloadRequests();
    }

    private void UpdateDetails(ServiceRequest request)
    {
        FindControl<TextBlock>("RequestTitle")!.Text = DisplayTitle(request);
        FindControl<TextBlock>("RequestSubtitle")!.Text = $"Заявка {ShortId(request.Id)} · {request.CustomerName} · {request.DeviceModel}";
        FindControl<TextBlock>("RequestStatus")!.Text = StatusTitle(request.Status);
        FindControl<TextBlock>("RequestCustomer")!.Text = EmptyAsDash(request.CustomerName);
        FindControl<TextBlock>("RequestDevice")!.Text = EmptyAsDash(request.DeviceModel);
        FindControl<TextBlock>("RequestCreated")!.Text = request.CreatedAt?.ToLocalTime().ToString("dd.MM.yyyy HH:mm") ?? "—";
        FindControl<TextBlock>("RequestOwner")!.Text = EmptyAsDash(request.AssignedTo ?? (_managerRole ? "—" : "Менеджер"));
        FindControl<Button>("OpenChecklistButton")!.IsEnabled = true;
    }

    private void ClearDetails()
    {
        FindControl<TextBlock>("RequestTitle")!.Text = "Заявок пока нет";
        FindControl<TextBlock>("RequestSubtitle")!.Text = _managerRole
            ? "Сначала подключите 2.48 и загрузите сохранённый список заявок."
            : "На этом компьютере пока нет сохранённых заявок мастера.";
        FindControl<TextBlock>("RequestStatus")!.Text = "Нет заявки";
        FindControl<TextBlock>("RequestCustomer")!.Text = "—";
        FindControl<TextBlock>("RequestDevice")!.Text = "—";
        FindControl<TextBlock>("RequestCreated")!.Text = "—";
        FindControl<TextBlock>("RequestOwner")!.Text = "—";
        FindControl<Button>("OpenChecklistButton")!.IsEnabled = false;
    }

    private static string DisplayTitle(ServiceRequest request) =>
        string.IsNullOrWhiteSpace(request.CustomerDescription)
            ? $"{request.DeviceModel} · заявка"
            : request.CustomerDescription.Trim();

    private static string EmptyAsDash(string? value) => string.IsNullOrWhiteSpace(value) ? "—" : value;
    private static string ShortId(string id) => id.Length > 8 ? id[..8] : id;
    private static string StatusTitle(ServisLegko.V3.Core.Domain.RequestStatus status) => status switch
    {
        ServisLegko.V3.Core.Domain.RequestStatus.InProgress => "В работе",
        ServisLegko.V3.Core.Domain.RequestStatus.Ready => "Ожидает отчёт",
        ServisLegko.V3.Core.Domain.RequestStatus.Completed => "Завершена",
        ServisLegko.V3.Core.Domain.RequestStatus.Accepted => "Принята",
        _ => "Новая"
    };

    private T FindControl<T>(string name) where T : Control => this.FindControl<T>(name)!;
}
