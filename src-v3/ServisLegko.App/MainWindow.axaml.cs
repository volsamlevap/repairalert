using Avalonia;
using Avalonia.Controls;
using Avalonia.Styling;
using Avalonia.Threading;
using ServisLegko.V3.Core.Application;
using ServisLegko.V3.Core.Domain;
using ServisLegko.V3.Core.Network;
using ServisLegko.V3.Core.Security;

namespace ServisLegko.V3.App;

public partial class MainWindow : Window
{
    private bool _dark;
    private bool _managerRole;
    private readonly LegacyRequestRepository _requests = new();
    private readonly NetworkProfileStore _networkProfileStore = new();
    private readonly PlatformCredentialStore _credentialStore = new();
    private readonly NetworkProfile _networkProfile;
    private readonly MasterConnectionClient _masterClient = new();
    private readonly MasterConnectionServer _masterServer;
    private readonly ChecklistDeliveryQueue _checklistQueue = new();
    private readonly ChecklistInboxStore _checklistInbox = new();
    private readonly CancellationTokenSource _deliveryStopping = new();
    private readonly ChecklistDeliveryPump _deliveryPump;
    private readonly Dictionary<string, ServiceRequest> _liveRemoteRequests = new(StringComparer.Ordinal);
    private bool _receivingRemoteSnapshot;
    private bool _hasRemoteSnapshot;
    private IReadOnlyList<ServiceRequest> _loadedRequests = Array.Empty<ServiceRequest>();
    private ServiceRequest? _selectedRequest;

    public MainWindow()
    {
        InitializeComponent();
        _dark = Application.Current?.RequestedThemeVariant == ThemeVariant.Dark;
        _networkProfile = _networkProfileStore.Load();
        _masterServer = new MasterConnectionServer(_requests.LoadMasterRequests, _credentialStore);
        _deliveryPump = new ChecklistDeliveryPump(_checklistQueue, _masterServer.SendToPeerAsync);
        this.FindControl<TextBox>("MasterAddressBox")!.Text = _networkProfile.MasterAddress;
        _masterClient.MessageReceived += OnMasterMessage;
        _masterClient.Disconnected += OnMasterDisconnected;
        _masterServer.SecurityEvent += message => Dispatcher.UIThread.Post(() => SetConnectionStatus(message, false));
        _masterServer.AuthorizedMessageReceived += (peerId, message) =>
        {
            if (message.Type == "message_ack") _deliveryPump.Acknowledge(message.MessageId);
        };
        _masterServer.PeerConnected += _ => Dispatcher.UIThread.Post(() => SetConnectionStatus("Менеджер подключён", true));
        _masterServer.PeerDisconnected += _ => Dispatcher.UIThread.Post(() => SetConnectionStatus("Менеджер отключён", false));
        Closed += async (_, _) =>
        {
            await _masterClient.DisposeAsync();
            _deliveryStopping.Cancel();
            await _masterServer.DisposeAsync();
            _deliveryStopping.Dispose();
        };
        _ = StartMasterServerAsync();
        _ = _deliveryPump.RunAsync(_deliveryStopping.Token);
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
            request.AccessCode, request.RemotePeerId, _checklistQueue).Show(this);
    }

    private void OnOpenDiagnostics(object? sender, Avalonia.Interactivity.RoutedEventArgs e) =>
        new DiagnosticsWindow().Show(this);

    private async void OnRoleToggle(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        _managerRole = !_managerRole;
        if (_managerRole) await _masterServer.StopAsync();
        else await StartMasterServerAsync();
        ReloadRequests();
    }

    private async Task StartMasterServerAsync()
    {
        try
        {
            await _masterServer.StartAsync();
            if (!_managerRole) SetConnectionStatus("Сервер мастера · порт 47891", true);
        }
        catch (Exception exception)
        {
            SetConnectionStatus("Не удалось запустить сервер: " + exception.Message, false);
        }
    }

    private async void OnAddPeer(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (_managerRole || !_masterServer.IsRunning) return;
        var code = _masterServer.BeginPairing();
        var dialog = new Window
        {
            Title = "Добавить менеджера",
            Width = 380,
            Height = 210,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = this.Background
        };
        var panel = new StackPanel { Margin = new Thickness(24), Spacing = 12 };
        panel.Children.Add(new TextBlock { Text = "Введите этот одноразовый код на компьютере менеджера. Код действует 5 минут.", TextWrapping = Avalonia.Media.TextWrapping.Wrap });
        panel.Children.Add(new TextBlock { Text = code, FontSize = 34, FontWeight = Avalonia.Media.FontWeight.Bold, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center });
        var close = new Button { Content = "Готово", HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch };
        close.Click += (_, _) => dialog.Close();
        panel.Children.Add(close);
        dialog.Content = panel;
        await dialog.ShowDialog(this);
    }

    private async void OnConnectMaster(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (!_managerRole) return;
        var addressBox = this.FindControl<TextBox>("MasterAddressBox")!;
        var button = this.FindControl<Button>("ConnectButton")!;
        if (_masterClient.IsAuthorized)
        {
            _masterClient.Disconnect();
            SetConnectionStatus("Соединение закрыто", false);
            return;
        }

        var address = addressBox.Text?.Trim() ?? "";
        if (address.Length == 0)
        {
            SetConnectionStatus("Введите IP или MagicDNS-имя мастера", false);
            return;
        }
        _networkProfile.MasterAddress = address;
        _networkProfileStore.Save(_networkProfile);
        button.IsEnabled = false;
        SetConnectionStatus($"Подключаемся к {address}…", false);
        try
        {
            var savedSecret = _credentialStore.Read(MasterSecretKey(_networkProfile.ClientId));
            var secret = await _masterClient.ConnectAsync(address, _networkProfile.ClientId,
                Environment.UserName, Environment.MachineName, savedSecret, RequestPairingCodeAsync);
            var secretStored = true;
            try { _credentialStore.Write(MasterSecretKey(_networkProfile.ClientId), secret); }
            catch (Exception credentialError)
            {
                secretStored = false;
                SetConnectionStatus("Подключено; ключ не сохранён в системном хранилище: " + credentialError.Message, false);
            }
            button.Content = "Отключиться";
            if (secretStored) SetConnectionStatus("Подключено · синхронизируем заявки", true);
        }
        catch (OperationCanceledException)
        {
            SetConnectionStatus("Подключение отменено", false);
        }
        catch (Exception exception)
        {
            SetConnectionStatus(exception.Message, false);
        }
        finally { button.IsEnabled = true; }
    }

    private void ReloadRequests()
    {
        var selectedId = _selectedRequest?.Id;
        _loadedRequests = _managerRole
            ? _hasRemoteSnapshot ? _liveRemoteRequests.Values.OrderByDescending(item => item.CreatedAt).ToList() : _requests.LoadManagerRequests()
            : _requests.LoadMasterRequests();
        _selectedRequest = _loadedRequests.FirstOrDefault(request => request.Id == selectedId) ?? _loadedRequests.FirstOrDefault();
        this.FindControl<Button>("RoleButton")!.Content = _managerRole ? "Роль · менеджер" : "Роль · мастер";
        this.FindControl<Button>("AddPeerButton")!.IsVisible = !_managerRole;
        this.FindControl<Button>("AddPeerButton")!.IsVisible = !_managerRole;
        this.FindControl<TextBox>("MasterAddressBox")!.IsVisible = _managerRole;
        this.FindControl<Button>("ConnectButton")!.IsVisible = _managerRole;
        this.FindControl<Button>("ConnectButton")!.Content = _masterClient.IsAuthorized ? "Отключиться" : "Подключить";
        this.FindControl<TextBlock>("RequestCount")!.Text = _loadedRequests.Count.ToString();

        var list = this.FindControl<StackPanel>("RequestList")!;
        var empty = this.FindControl<TextBlock>("NoRequestsText")!;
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
        this.FindControl<TextBlock>("RequestTitle")!.Text = DisplayTitle(request);
        this.FindControl<TextBlock>("RequestSubtitle")!.Text = $"Заявка {ShortId(request.Id)} · {request.CustomerName} · {request.DeviceModel}";
        this.FindControl<TextBlock>("RequestStatus")!.Text = StatusTitle(request.Status);
        this.FindControl<TextBlock>("RequestCustomer")!.Text = EmptyAsDash(request.CustomerName);
        this.FindControl<TextBlock>("RequestDevice")!.Text = EmptyAsDash(request.DeviceModel);
        this.FindControl<TextBlock>("RequestCreated")!.Text = request.CreatedAt?.ToLocalTime().ToString("dd.MM.yyyy HH:mm") ?? "—";
        this.FindControl<TextBlock>("RequestOwner")!.Text = EmptyAsDash(request.AssignedTo ?? (_managerRole ? "—" : "Менеджер"));
        this.FindControl<Button>("OpenChecklistButton")!.IsEnabled = !_managerRole;
    }

    private void ClearDetails()
    {
        this.FindControl<TextBlock>("RequestTitle")!.Text = "Заявок пока нет";
        this.FindControl<TextBlock>("RequestSubtitle")!.Text = _managerRole
            ? _hasRemoteSnapshot ? "По подключению мастера заявок не найдено." : "Подключитесь к мастеру по LAN-адресу или Tailscale IP / MagicDNS."
            : "На этом компьютере пока нет сохранённых заявок мастера.";
        this.FindControl<TextBlock>("RequestStatus")!.Text = "Нет заявки";
        this.FindControl<TextBlock>("RequestCustomer")!.Text = "—";
        this.FindControl<TextBlock>("RequestDevice")!.Text = "—";
        this.FindControl<TextBlock>("RequestCreated")!.Text = "—";
        this.FindControl<TextBlock>("RequestOwner")!.Text = "—";
        this.FindControl<Button>("OpenChecklistButton")!.IsEnabled = false;
    }

    private static string DisplayTitle(ServiceRequest request) =>
        string.IsNullOrWhiteSpace(request.CustomerDescription)
            ? $"{request.DeviceModel} · заявка"
            : request.CustomerDescription.Trim();

    private static string EmptyAsDash(string? value) => string.IsNullOrWhiteSpace(value) ? "—" : value;
    private static string MasterSecretKey(string clientId) => "ServisLegko.3.0.Master." + clientId;
    private static string ShortId(string id) => id.Length > 8 ? id[..8] : id;
    private static string StatusTitle(ServisLegko.V3.Core.Domain.RequestStatus status) => status switch
    {
        ServisLegko.V3.Core.Domain.RequestStatus.InProgress => "В работе",
        ServisLegko.V3.Core.Domain.RequestStatus.Ready => "Ожидает отчёт",
        ServisLegko.V3.Core.Domain.RequestStatus.Completed => "Завершена",
        ServisLegko.V3.Core.Domain.RequestStatus.Accepted => "Принята",
        _ => "Новая"
    };

    private async Task<string?> RequestPairingCodeAsync(CancellationToken cancellationToken)
    {
        var dialog = new Window
        {
            Title = "Сопряжение с мастером",
            Width = 390,
            Height = 230,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = this.Background
        };
        var code = new TextBox { Watermark = "6 цифр", MaxLength = 6, FontSize = 22, HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Center };
        var submit = new Button { Content = "Подключить", IsEnabled = false, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch };
        var cancel = new Button { Content = "Отмена", HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch };
        code.TextChanged += (_, _) => submit.IsEnabled = code.Text is { Length: 6 } value && value.All(char.IsDigit);
        submit.Click += (_, _) => dialog.Close(code.Text);
        cancel.Click += (_, _) => dialog.Close(null);
        var panel = new StackPanel { Margin = new Thickness(22), Spacing = 12 };
        panel.Children.Add(new TextBlock
        {
            Text = "На компьютере мастера нажмите «Добавить компьютер» и введите показанный одноразовый код.",
            TextWrapping = Avalonia.Media.TextWrapping.Wrap
        });
        panel.Children.Add(code);
        panel.Children.Add(submit);
        panel.Children.Add(cancel);
        dialog.Content = panel;
        using var registration = cancellationToken.Register(() => Dispatcher.UIThread.Post(() => dialog.Close(null)));
        return await dialog.ShowDialog<string?>(this);
    }

    private void OnMasterMessage(WireMessage message) => Dispatcher.UIThread.Post(() =>
    {
        if (message.Type is "checklist_intake" or "checklist_final")
        {
            try
            {
                _checklistInbox.Store(new StoredChecklistMessage(message.MessageId, message.JobId,
                    message.Type, message.Text, DateTimeOffset.UtcNow));
                _ = _masterClient.SendAsync(WireMessage.Ack(message.JobId, message.MessageId));
                SetConnectionStatus("Чек-лист получен и сохранён", true);
            }
            catch (Exception exception) { SetConnectionStatus("Не удалось сохранить чек-лист: " + exception.Message, false); }
            return;
        }
        switch (message.Type)
        {
            case "job_sync_begin":
                _liveRemoteRequests.Clear();
                _receivingRemoteSnapshot = true;
                break;
            case "job_info":
                _liveRemoteRequests[message.JobId] = new ServiceRequest(
                    message.JobId,
                    message.Client,
                    message.Device,
                    message.Text,
                    message.Status switch
                    {
                        "accepted" => ServisLegko.V3.Core.Domain.RequestStatus.InProgress,
                        "awaiting_report" => ServisLegko.V3.Core.Domain.RequestStatus.Ready,
                        "done" => ServisLegko.V3.Core.Domain.RequestStatus.Completed,
                        _ => ServisLegko.V3.Core.Domain.RequestStatus.New
                    },
                    message.SentAt == default ? null : new DateTimeOffset(message.SentAt).ToLocalTime(),
                    message.Reason,
                    message.UserName,
                    message.Serial,
                    message.Urgent,
                    message.ClientId);
                break;
            case "job_force_removed":
                _liveRemoteRequests.Remove(message.JobId);
                break;
            case "job_sync_end":
                _receivingRemoteSnapshot = false;
                _hasRemoteSnapshot = true;
                break;
            default:
                return;
        }
        if (!_receivingRemoteSnapshot || message.Type == "job_sync_end") ReloadRequests();
    });

    private void OnMasterDisconnected() => Dispatcher.UIThread.Post(() =>
    {
        SetConnectionStatus("Соединение с мастером потеряно", false);
        this.FindControl<Button>("ConnectButton")!.Content = "Подключить";
    });

    private void SetConnectionStatus(string message, bool connected)
    {
        this.FindControl<TextBlock>("ConnectionStatusText")!.Text = message;
        this.FindControl<TextBlock>("ConnectionStatusText")!.Foreground = new Avalonia.Media.SolidColorBrush(
            Avalonia.Media.Color.Parse(connected ? "#26835A" : "#657382"));
    }
}
