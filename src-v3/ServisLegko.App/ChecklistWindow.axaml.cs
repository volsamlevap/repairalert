using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using ServisLegko.Core.Checklist;
using ServisLegko.V3.Core.Application;

namespace ServisLegko.V3.App;

public partial class ChecklistWindow : Window
{
    private readonly string _orderId;
    private readonly string _master;
    private readonly ChecklistDraftStore _draftStore;
    private readonly IntakeChecklistSession _session;
    private readonly DispatcherTimer _saveTimer;
    private bool _batteryInputValid = true;

    private T FindControl<T>(string name) where T : Control => this.FindControl<T>(name)!;

    public ChecklistWindow() : this("demo-16-pro", "iPhone 16 Pro", "Паша") { }

    public ChecklistWindow(string orderId, string deviceModel, string master)
    {
        InitializeComponent();
        _orderId = orderId;
        _master = master;
        _draftStore = new ChecklistDraftStore(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ServisLegko", "3.0", "checklists"));
        var draft = _draftStore.Load(orderId, ChecklistPhaseNames.Intake);
        _session = new IntakeChecklistSession(draft: draft);

        FindControl<TextBlock>("RequestCaption")!.Text = $"Заявка · {orderId} · {master}";
        var device = _session.Device;
        FindControl<TextBox>("ModelBox")!.Text = string.IsNullOrWhiteSpace(device.Model) ? deviceModel : device.Model;
        FindControl<TextBox>("ColorBox")!.Text = device.Color;
        FindControl<TextBox>("MemoryBox")!.Text = device.Memory;
        FindControl<TextBox>("ImeiBox")!.Text = device.Imei;
        FindControl<TextBox>("BatteryBox")!.Text = device.BatteryPercent?.ToString(CultureInfo.InvariantCulture) ?? "";
        FindControl<TextBox>("AccessoriesBox")!.Text = device.Accessories;

        foreach (var name in new[] { "ModelBox", "ColorBox", "MemoryBox", "ImeiBox", "BatteryBox", "AccessoriesBox" })
            FindControl<TextBox>(name)!.TextChanged += OnDeviceFieldChanged;

        FindControl<Button>("CompleteButton")!.IsEnabled = false;
        _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
        _saveTimer.Tick += (_, _) =>
        {
            _saveTimer.Stop();
            SaveDraft();
        };
        Closed += (_, _) =>
        {
            _saveTimer.Stop();
            SaveDraft();
        };
        RenderChecklist();
        UpdateCompletionState();
    }

    private void RenderChecklist()
    {
        var host = FindControl<StackPanel>("ChecklistHost")!;
        host.Children.Clear();

        foreach (var group in _session.Config.Groups)
        {
            var groupPanel = new StackPanel { Spacing = 8 };
            var titleRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), ColumnSpacing = 8 };
            titleRow.Children.Add(new TextBlock
            {
                Text = group.Title,
                FontSize = 16,
                FontWeight = FontWeight.SemiBold,
                VerticalAlignment = VerticalAlignment.Center
            });
            titleRow.Children.Add(new TextBlock
            {
                Text = $"{group.Items.Count(item => _session.GetState(item.Id) != ItemState.Empty)} / {group.Items.Count}",
                Classes = { "muted" },
                VerticalAlignment = VerticalAlignment.Center
            }.AlsoSetColumn(1));

            if (!group.Mandatory && group.BulkOk)
            {
                var allOk = new Button
                {
                    Content = "Все исправно",
                    Padding = new Thickness(10, 5),
                    IsEnabled = _session.IsGroupEnabled(group.Id)
                };
                allOk.Click += (_, _) =>
                {
                    _session.ApplyAllOk(group.Id);
                    RenderChecklist();
                    UpdateCompletionState();
                    ScheduleSave();
                };
                titleRow.Children.Add(allOk.AlsoSetColumn(2));
            }

            groupPanel.Children.Add(titleRow);
            foreach (var item in group.Items) groupPanel.Children.Add(BuildItem(item));

            var card = new Border
            {
                Classes = { "checklist-card" },
                Padding = new Thickness(12),
                CornerRadius = new CornerRadius(10),
                BorderThickness = new Thickness(1),
                Child = groupPanel
            };
            host.Children.Add(card);
        }
    }

    private Control BuildItem(ChecklistItemConfig item)
    {
        var state = _session.GetState(item.Id);
        var enabled = _session.IsEnabled(item.Id);
        var panel = new StackPanel { Spacing = 6 };
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 12 };
        var description = new StackPanel { Spacing = 2 };
        description.Children.Add(new TextBlock { Text = item.Title, FontWeight = FontWeight.Medium });
        if (!string.IsNullOrWhiteSpace(item.Hint))
            description.Children.Add(new TextBlock
            {
                Text = item.Hint,
                FontSize = 12,
                Classes = { "muted" },
                TextWrapping = TextWrapping.Wrap
            });
        row.Children.Add(description);

        var options = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, VerticalAlignment = VerticalAlignment.Center };
        AddStateButton(options, item, ItemState.Ok, "✓", "Исправно", state, enabled);
        AddStateButton(options, item, ItemState.Bad, "✕", "Дефект", state, enabled);
        if (item.AllowNa) AddStateButton(options, item, ItemState.Na, "—", "Не проверено", state, enabled);
        row.Children.Add(options.AlsoSetColumn(1));
        panel.Children.Add(row);

        var comment = new TextBox
        {
            Watermark = string.IsNullOrWhiteSpace(item.CommentHint) ? "Комментарий к пункту" : item.CommentHint,
            Text = _session.GetComment(item.Id),
            AcceptsReturn = true,
            MinHeight = 34,
            IsVisible = !string.IsNullOrWhiteSpace(_session.GetComment(item.Id))
        };
        var commentToggle = new Button
        {
            Content = comment.IsVisible ? "Скрыть комментарий" : "Добавить комментарий",
            Padding = new Thickness(9, 4),
            HorizontalAlignment = HorizontalAlignment.Left
        };
        commentToggle.Click += (_, _) =>
        {
            comment.IsVisible = !comment.IsVisible;
            commentToggle.Content = comment.IsVisible ? "Скрыть комментарий" : "Добавить комментарий";
        };
        comment.TextChanged += (_, _) =>
        {
            _session.SetComment(item.Id, comment.Text);
            ScheduleSave();
        };
        panel.Children.Add(commentToggle);
        panel.Children.Add(comment);

        if (item.HasParts)
        {
            var parts = new WrapPanel { Orientation = Orientation.Horizontal, ItemWidth = double.NaN, ItemHeight = double.NaN };
            var selectedParts = _session.GetFailedParts(item.Id).ToHashSet(StringComparer.Ordinal);
            foreach (var partName in item.Parts!)
            {
                var check = new CheckBox { Content = partName, IsChecked = selectedParts.Contains(partName), Margin = new Thickness(0, 0, 12, 0) };
                check.IsEnabled = enabled;
                check.IsCheckedChanged += (_, _) =>
                {
                    var chosen = parts.Children.OfType<CheckBox>()
                        .Where(option => option.IsChecked == true)
                        .Select(option => option.Content?.ToString() ?? "")
                        .Where(value => value.Length > 0)
                        .ToList();
                    _session.SetFailedParts(item.Id, chosen);
                    if (chosen.Count > 0) _session.SetState(item.Id, ItemState.Bad);
                    RenderChecklist();
                    ScheduleSave();
                };
                parts.Children.Add(check);
            }
            panel.Children.Add(parts);
        }

        return new Border
        {
            Classes = { "checklist-row" },
            Padding = new Thickness(10, 8),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = panel,
            Opacity = enabled ? 1 : 0.55
        };
    }

    private void AddStateButton(Panel options, ChecklistItemConfig item, ItemState target, string symbol,
        string label, ItemState selected, bool enabled)
    {
        var button = new Button
        {
            Content = $"{symbol} {label}",
            Padding = new Thickness(9, 6),
            IsEnabled = enabled,
            Background = selected == target ? new SolidColorBrush(Color.Parse(target switch
            {
                ItemState.Ok => "#E7F4EC",
                ItemState.Bad => "#FBEAEA",
                _ => "#E9EDF2"
            })) : null
        };
        button.Click += (_, _) =>
        {
            _session.SetState(item.Id, _session.GetState(item.Id) == target ? ItemState.Empty : target);
            RenderChecklist();
            UpdateCompletionState();
            ScheduleSave();
        };
        options.Children.Add(button);
    }

    private void OnDeviceFieldChanged(object? sender, TextChangedEventArgs e)
    {
        UpdateCompletionState();
        ScheduleSave();
    }

    private void OnDeviceDead(object? sender, RoutedEventArgs e)
    {
        _session.MarkDeviceDead();
        RenderChecklist();
        UpdateCompletionState();
        ScheduleSave();
    }

    private void OnSaveDraft(object? sender, RoutedEventArgs e) => SaveDraft();

    private void OnComplete(object? sender, RoutedEventArgs e)
    {
        var device = ReadDevice();
        if (!_batteryInputValid || !_session.CanSave(device)) return;
        try
        {
            _draftStore.Save(_session.CreateResult(_orderId, _master, device, DateTimeOffset.UtcNow));
            FindControl<TextBlock>("SaveState")!.Text = "Приёмка сохранена на этом компьютере. Синхронизация с менеджером появится после подключения обмена.";
        }
        catch (Exception exception)
        {
            FindControl<TextBlock>("SaveState")!.Text = $"Не удалось сохранить: {exception.Message}";
        }
    }

    private void ScheduleSave()
    {
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    private void SaveDraft()
    {
        var device = ReadDevice();
        try
        {
            _draftStore.Save(_session.CreateDraftResult(_orderId, _master, device, DateTimeOffset.UtcNow));
            FindControl<TextBlock>("SaveState")!.Text = _batteryInputValid
                ? $"Черновик сохранён · {DateTime.Now:HH:mm:ss}"
                : "Черновик сохранён · проверьте процент аккумулятора";
        }
        catch (Exception exception)
        {
            FindControl<TextBlock>("SaveState")!.Text = $"Не удалось сохранить черновик: {exception.Message}";
        }
        UpdateCompletionState();
    }

    private ChecklistDevice ReadDevice()
    {
        var batteryText = FindControl<TextBox>("BatteryBox")!.Text?.Trim();
        int? battery = null;
        _batteryInputValid = true;
        if (!string.IsNullOrEmpty(batteryText))
        {
            if (!int.TryParse(batteryText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) || value is < 1 or > 100)
                _batteryInputValid = false;
            else battery = value;
        }
        return new ChecklistDevice
        {
            Model = FindControl<TextBox>("ModelBox")!.Text?.Trim() ?? "",
            Color = FindControl<TextBox>("ColorBox")!.Text?.Trim() ?? "",
            Memory = FindControl<TextBox>("MemoryBox")!.Text?.Trim() ?? "",
            Imei = FindControl<TextBox>("ImeiBox")!.Text?.Trim() ?? "",
            BatteryPercent = battery,
            Accessories = FindControl<TextBox>("AccessoriesBox")!.Text?.Trim() ?? ""
        };
    }

    private void UpdateCompletionState()
    {
        var device = ReadDevice();
        FindControl<Button>("CompleteButton")!.IsEnabled = _batteryInputValid && _session.CanSave(device);
        if (!_batteryInputValid)
            FindControl<TextBlock>("SaveState")!.Text = "АКБ: укажите целое число от 1 до 100 или оставьте поле пустым.";
    }
}

internal static class ChecklistControlExtensions
{
    public static T AlsoSetColumn<T>(this T control, int column) where T : Control
    {
        Grid.SetColumn(control, column);
        return control;
    }
}
