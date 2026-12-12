using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using ServisLegko.V3.Core.Application;
using ServisLegko.V3.Core.Domain;
using ServisLegko.V3.Core.Infrastructure;
using ServisLegko.V3.Core.Ports;

namespace ServisLegko.V3.App;

public partial class DiagnosticsWindow : Window
{
    private readonly LibimobileDeviceDiagnosticsProvider _provider = new();
    private readonly CrashReportAnalyzer _analyzer = new();
    private readonly CancellationTokenSource _closing = new();
    private DeviceConnection? _device;
    private bool _busy;

    public DiagnosticsWindow()
    {
        InitializeComponent();
        Closed += (_, _) => _closing.Cancel();
    }

    private async void OnFindDevice(object? sender, RoutedEventArgs e)
    {
        if (_busy) return;
        SetBusy(true, "Проверяю USB-подключение…");
        try
        {
            _device = await _provider.FindConnectedDeviceAsync(_closing.Token);
            if (_device is null)
            {
                this.FindControl<TextBlock>("DeviceTitle")!.Text = "Устройство не найдено";
                this.FindControl<TextBlock>("DeviceSubtitle")!.Text = "Проверьте подключение кабеля и доверие компьютеру.";
                this.FindControl<Button>("PairDeviceButton")!.IsVisible = false;
                this.FindControl<Button>("CollectButton")!.IsEnabled = false;
                SetStatus(_provider.LastError ?? "Подключите и разблокируйте iPhone.", false);
                return;
            }

            this.FindControl<TextBlock>("DeviceTitle")!.Text = _device.ProductType;
            this.FindControl<TextBlock>("DeviceSubtitle")!.Text = $"iOS {_device.OsVersion ?? "версия не прочитана"} · ID {ShortId(_device.DeviceId)} · {(_device.IsTrusted ? "доверено" : "нужно доверие")}";
            this.FindControl<Button>("PairDeviceButton")!.IsVisible = !_device.IsTrusted;
            this.FindControl<Button>("CollectButton")!.IsEnabled = _device.IsTrusted;
            SetStatus(_device.IsTrusted ? "Устройство подключено и доверено. Можно прочитать доступные отчёты." : "Разблокируйте iPhone, нажмите «Доверять» на телефоне, затем выполните сопряжение.", _device.IsTrusted);
        }
        catch (OperationCanceledException) { }
        catch (Exception exception) { SetStatus(exception.Message, false); }
        finally { SetBusy(false); }
    }

    private async void OnPairDevice(object? sender, RoutedEventArgs e)
    {
        if (_busy || _device is null) return;
        SetBusy(true, "Запрашиваю доверие на iPhone…");
        try
        {
            var paired = await _provider.PairDeviceAsync(_device.DeviceId, _closing.Token);
            if (!paired) SetStatus(_provider.LastError ?? "Сопряжение не завершено.", false);
            else SetStatus("Сопряжение подтверждено. Обновляю сведения устройства…", true);
        }
        catch (OperationCanceledException) { }
        catch (Exception exception) { SetStatus(exception.Message, false); }
        finally
        {
            SetBusy(false);
            if (!_closing.IsCancellationRequested) await FindAfterPairAsync();
        }
    }

    private async Task FindAfterPairAsync()
    {
        try
        {
            _device = await _provider.FindConnectedDeviceAsync(_closing.Token);
            if (_device is null) { SetStatus(_provider.LastError ?? "Устройство отключилось.", false); return; }
            this.FindControl<TextBlock>("DeviceTitle")!.Text = _device.ProductType;
            this.FindControl<TextBlock>("DeviceSubtitle")!.Text = $"iOS {_device.OsVersion ?? "версия не прочитана"} · ID {ShortId(_device.DeviceId)} · {(_device.IsTrusted ? "доверено" : "нужно доверие")}";
            this.FindControl<Button>("PairDeviceButton")!.IsVisible = !_device.IsTrusted;
            this.FindControl<Button>("CollectButton")!.IsEnabled = _device.IsTrusted;
            SetStatus(_device.IsTrusted ? "Устройство готово к чтению отчётов." : "Подтвердите «Доверять этому компьютеру» на iPhone.", _device.IsTrusted);
        }
        catch (Exception exception) when (exception is not OperationCanceledException) { SetStatus(exception.Message, false); }
    }

    private async void OnCollectReports(object? sender, RoutedEventArgs e)
    {
        if (_busy || _device is not { IsTrusted: true } device) return;
        SetBusy(true, "Сохраняю копии доступных отчётов…");
        try
        {
            var reports = await _provider.CollectReportsAsync(device, _closing.Token);
            var findings = await _analyzer.AnalyzeAsync(device, reports, _closing.Token);
            RenderFindings(findings);
            SetStatus(reports.Count == 0
                ? "Утилита завершилась, но доступных отчётов поддерживаемых форматов не найдено."
                : $"Сохранено и разобрано отчётов: {reports.Count}. Исходные копии находятся в локальном архиве.", reports.Count > 0);
        }
        catch (OperationCanceledException) { }
        catch (Exception exception) { SetStatus(exception.Message, false); }
        finally { SetBusy(false); }
    }

    private void RenderFindings(IReadOnlyList<DeviceDiagnostic> findings)
    {
        var list = this.FindControl<StackPanel>("FindingsList")!;
        list.Children.Clear();
        if (findings.Count == 0)
        {
            list.Children.Add(new TextBlock { Text = "Поддерживаемых отчётов не найдено.", Classes = { "muted" }, Margin = new Thickness(6) });
            return;
        }

        foreach (var finding in findings.OrderByDescending(item => item.OccurredAt))
        {
            var content = new StackPanel { Spacing = 7 };
            content.Children.Add(new TextBlock
            {
                Text = $"{KindTitle(finding.Kind)} · {finding.OccurredAt?.ToLocalTime().ToString("dd.MM.yyyy HH:mm") ?? "дата неизвестна"} · уверенность: {ConfidenceTitle(finding.Confidence)}",
                FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap
            });
            content.Children.Add(new TextBlock { Text = finding.Summary, TextWrapping = TextWrapping.Wrap });
            foreach (var evidence in finding.Evidence.Take(6))
                content.Children.Add(new TextBlock { Text = "• " + evidence, FontSize = 12, Classes = { "muted" }, TextWrapping = TextWrapping.Wrap });
            foreach (var check in finding.SuggestedChecks)
                content.Children.Add(new TextBlock { Text = "Проверить: " + check, FontSize = 12, TextWrapping = TextWrapping.Wrap });
            var card = new Border { Padding = new Thickness(12), CornerRadius = new CornerRadius(9), Child = content, Background = Background };
            list.Children.Add(card);
        }
    }

    private void SetBusy(bool value, string? status = null)
    {
        _busy = value;
        this.FindControl<Button>("FindDeviceButton")!.IsEnabled = !value;
        this.FindControl<Button>("PairDeviceButton")!.IsEnabled = !value;
        this.FindControl<Button>("CollectButton")!.IsEnabled = !value && _device?.IsTrusted == true;
        if (status is not null) SetStatus(status, false);
    }

    private void SetStatus(string message, bool success)
    {
        var text = this.FindControl<TextBlock>("StatusText")!;
        text.Text = message;
        text.Foreground = new SolidColorBrush(Color.Parse(success ? "#24845A" : "#657382"));
    }

    private static string ShortId(string value) => value.Length > 10 ? value[..10] + "…" : value;
    private static string KindTitle(DiagnosticReportKind kind) => kind switch
    {
        DiagnosticReportKind.Panic => "Kernel panic",
        DiagnosticReportKind.Jetsam => "Jetsam · память",
        DiagnosticReportKind.Thermal => "Тепловой отчёт",
        DiagnosticReportKind.AppCrash => "Сбой процесса",
        DiagnosticReportKind.Analytics => "Аналитика",
        _ => "Неизвестный отчёт"
    };
    private static string ConfidenceTitle(FindingConfidence value) => value switch
    {
        FindingConfidence.High => "высокая по типу отчёта",
        FindingConfidence.Medium => "средняя",
        _ => "низкая"
    };
}
