using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ServisLegko.Core.Checklist;

namespace RepairAlert;

/// <summary>
/// Окно «Проверка после ремонта» (модуль «Чеклист iPhone», 2.46, шаг 3): колонка приёмки
/// только для чтения, колонка «после» редактируется, метки «Устранено» / «Не устранено» /
/// «Новый дефект» выставляются автоматически по таблице раздела 7 ТЗ. «Завершить заявку»
/// заблокирована, пока есть пустые пункты или «Новый дефект» без комментария — причина
/// видна рядом с кнопкой. Диагностика видна всегда и выполняется заново; в журналах сбоев
/// учитываются записи новее времени приёмки (подсказка мастеру). Фото — с меткой фазы after.
/// </summary>
internal sealed class ChecklistFinalWindow : BaseWindow
{
    private static readonly string[] VideoExtensions = { ".mov", ".mp4", ".m4v", ".avi", ".mkv", ".3gp" };

    private readonly ChecklistConfig _config;
    private readonly string _orderId;
    private readonly ChecklistResult _intake;
    private readonly Func<Func<string, string, Task<string?>>> _deliverFactory;
    private readonly Action<ChecklistResult> _saved;

    private readonly Dictionary<string, ItemState> _states = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _comments = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<string>> _failedParts = new(StringComparer.Ordinal);
    private readonly List<FinalItemRow> _rows = new();
    private readonly Dictionary<string, TextBlock> _groupHeaders = new(StringComparer.Ordinal);
    private bool _filterAll; // false = «Только отличия» (по умолчанию, ТЗ раздел 9)
    private bool _loading;
    // Черновик на диск — с задержкой 400 мс (2.48): не писать файл на каждый символ
    private readonly DispatcherTimer _draftDebounce = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private bool _draftDirty;

    private TextBlock _banner = null!;
    private Border _bannerHost = null!;
    private Button _filterAllButton = null!;
    private Button _filterDiffButton = null!;
    private TextBox _batteryBox = null!;
    private TextBox _masterCommentBox = null!;
    private Button _finishButton = null!;
    private TextBlock _finishHint = null!;
    private TextBlock _photoHint = null!;
    private TextBlock _photoCount = null!;
    private int _photos;
    private int _videos;
    private Button _liquidNotOpened = null!;
    private Button _liquidClean = null!;
    private Button _liquidTriggered = null!;
    private string _liquidName = LiquidIndicatorNames.NotOpened;

    public ChecklistFinalWindow(
        string orderId,
        ChecklistResult intake,
        Func<Func<string, string, Task<string?>>> deliverFactory,
        Action<ChecklistResult> onSaved)
    {
        _config = ChecklistService.Config;
        _orderId = orderId;
        _intake = intake;
        _deliverFactory = deliverFactory;
        _saved = onSaved;

        Ui.Prepare(this, "Проверка после ремонта · Заявка " + orderId, 1020, 780, 940, 700);
        ResizeMode = ResizeMode.CanResize;
        Background = ChecklistUi.Bg;
        Foreground = ChecklistUi.TextBrush;

        var root = new Grid { Margin = new Thickness(22, 16, 22, 14) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // заголовок
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // шапка устройства
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // баннер о новых дефектах
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // фильтр
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // шапка таблицы
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // пункты
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // комментарий мастера
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // предупреждение о фото
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // подвал
        Content = root;

        BuildTitle(root);
        BuildDeviceCard(root);
        BuildBanner(root);
        BuildFilter(root);
        BuildTableHeader(root);
        BuildRows(root);
        BuildMasterComment(root);
        BuildFooter(root);

        LoadDraft();
        RefreshAll();

        _draftDebounce.Tick += (_, _) => { _draftDebounce.Stop(); SaveDraftNow(); };
        // Закрытие окна: недописанный по таймеру черновик сохраняем сразу, чтобы не потерять
        Closed += (_, _) => { _draftDebounce.Stop(); SaveDraftNow(); };
    }

    private void BuildTitle(Grid root)
    {
        var stack = new StackPanel();
        stack.Children.Add(new TextBlock
        {
            Text = "Проверка после ремонта",
            FontSize = 20,
            FontWeight = FontWeights.SemiBold,
            Foreground = ChecklistUi.TextBrush
        });
        stack.Children.Add(ChecklistUi.MutedText(
            "Заявка " + _orderId + " · приёмка: " + _intake.SavedAt.ToLocalTime().ToString("dd.MM.yyyy HH:mm") +
            " · клавиши 1/2/3 — отметки, Ctrl+Enter — завершить", 12));
        root.Children.Add(stack);
    }

    private void BuildDeviceCard(Grid root)
    {
        var card = new Border
        {
            Background = ChecklistUi.CardBg,
            BorderBrush = ChecklistUi.CardEdge,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(16, 10, 16, 10),
            Margin = new Thickness(0, 10, 0, 8),
            SnapsToDevicePixels = true
        };
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        card.Child = grid;

        var device = _intake.Device;
        var modelLine = device.Model +
                        (device.Color.Length > 0 ? " · " + device.Color : "") +
                        (device.Memory.Length > 0 ? " · " + device.Memory : "");
        var deviceStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        deviceStack.Children.Add(new TextBlock
        {
            Text = modelLine.Length > 0 ? modelLine : "Устройство",
            FontSize = 16,
            FontWeight = FontWeights.SemiBold,
            Foreground = ChecklistUi.TextBrush,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        // признаки влаги, отмеченные на приёмке (2.47), — просто напоминание текстом
        var signsNote = device.LiquidIndicator switch
        {
            LiquidIndicatorNames.Signs => " · признаки влаги при приёмке: есть",
            LiquidIndicatorNames.NoSigns => " · признаков влаги при приёмке не было",
            _ => ""
        };
        deviceStack.Children.Add(ChecklistUi.MutedText(
            (device.Imei.Length > 0 ? "IMEI " + device.Imei : "IMEI не указан") + signsNote, 12));
        grid.Children.Add(deviceStack);

        // Датчики влаги — статус логичен именно перед выдачей, поэтому выбирается здесь,
        // в проверке после ремонта, а не на приёмке (2.47)
        var liquidPanel = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
        liquidPanel.Children.Add(ChecklistUi.MutedText("Датчики влаги", 11));
        var liquidButtons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 0) };
        _liquidNotOpened = LiquidButton("Не разбирался", LiquidIndicatorNames.NotOpened);
        _liquidClean = LiquidButton("Не сработали", LiquidIndicatorNames.Clean);
        _liquidTriggered = LiquidButton("Сработали", LiquidIndicatorNames.Triggered);
        liquidButtons.Children.Add(_liquidNotOpened);
        liquidButtons.Children.Add(_liquidClean);
        liquidButtons.Children.Add(_liquidTriggered);
        liquidPanel.Children.Add(liquidButtons);
        Grid.SetColumn(liquidPanel, 1);
        grid.Children.Add(liquidPanel);

        // АКБ: было → стало (ТЗ раздел 9)
        var battery = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        battery.Children.Add(new TextBlock
        {
            Text = "АКБ " + (device.BatteryPercent is int before ? before + " %" : "—") + " →",
            FontSize = 12,
            Foreground = ChecklistUi.MutedBrush,
            VerticalAlignment = VerticalAlignment.Center
        });
        _batteryBox = ChecklistUi.Field(device.BatteryPercent?.ToString() ?? "");
        _batteryBox.MaxLength = 3;
        _batteryBox.Width = 64;
        _batteryBox.MinHeight = 30;
        _batteryBox.Margin = new Thickness(6, 0, 0, 0);
        _batteryBox.ToolTip = "Ёмкость АКБ после ремонта: целое число от 1 до 100 (или пусто)";
        _batteryBox.TextChanged += (_, _) =>
        {
            RefreshFinishState();
            SaveDraft();
        };
        battery.Children.Add(_batteryBox);
        battery.Children.Add(new TextBlock
        {
            Text = "%",
            FontSize = 12,
            Foreground = ChecklistUi.MutedBrush,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(4, 0, 0, 0)
        });
        Grid.SetColumn(battery, 2);
        grid.Children.Add(battery);

        Grid.SetRow(card, 1);
        root.Children.Add(card);
    }

    // ---------- Датчики влаги (выбираются перед выдачей, 2.47) ----------

    private Button LiquidButton(string text, string name)
    {
        var button = new Button
        {
            Content = text,
            MinHeight = 30,
            Padding = new Thickness(10, 2, 10, 2),
            FontSize = 12,
            Margin = new Thickness(0, 0, 6, 0)
        };
        button.Click += (_, _) =>
        {
            _liquidName = name;
            PaintLiquid();
            SaveDraft();
        };
        return button;
    }

    private void PaintLiquid()
    {
        PaintLiquidButton(_liquidNotOpened, LiquidIndicatorNames.NotOpened);
        PaintLiquidButton(_liquidClean, LiquidIndicatorNames.Clean);
        PaintLiquidButton(_liquidTriggered, LiquidIndicatorNames.Triggered);
    }

    /// <summary>Цвета по смыслу: «не сработали» — зелёная, «сработали» — красная,
    /// «не разбирался» — спокойный серый.</summary>
    private void PaintLiquidButton(Button button, string name)
    {
        var active = _liquidName == name;
        button.Background = active ? name switch
        {
            LiquidIndicatorNames.Clean => ChecklistUi.OkBrush,
            LiquidIndicatorNames.Triggered => ChecklistUi.BadBrush,
            _ => ChecklistUi.MutedBrush
        } : ChecklistUi.FieldBg;
        button.Foreground = active ? Brushes.White : ChecklistUi.MutedBrush;
    }

    private void BuildBanner(Grid root)
    {
        _banner = new TextBlock
        {
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = ChecklistUi.WarnBrush,
            TextWrapping = TextWrapping.Wrap
        };
        _bannerHost = new Border
        {
            Background = ChecklistUi.CardBg,
            BorderBrush = ChecklistUi.WarnBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12, 8, 12, 8),
            Margin = new Thickness(0, 0, 0, 8),
            Visibility = Visibility.Collapsed,
            Child = _banner
        };
        Grid.SetRow(_bannerHost, 2);
        root.Children.Add(_bannerHost);
    }

    private void BuildFilter(Grid root)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
        row.Children.Add(new TextBlock
        {
            Text = "Показать:",
            FontSize = 12.5,
            Foreground = ChecklistUi.MutedBrush,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0)
        });
        _filterAllButton = FilterButton("Все пункты", true);
        _filterDiffButton = FilterButton("Только отличия", false);
        row.Children.Add(_filterAllButton);
        row.Children.Add(_filterDiffButton);
        row.Children.Add(new TextBlock
        {
            Text = "«Диагностика» видна всегда · скрываются пункты, где состояние совпало с приёмкой",
            FontSize = 11.5,
            Foreground = ChecklistUi.MutedBrush,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 0, 0),
            TextWrapping = TextWrapping.Wrap
        });
        Grid.SetRow(row, 3);
        root.Children.Add(row);
        PaintFilter();
    }

    private Button FilterButton(string text, bool all)
    {
        var button = new Button
        {
            Content = text,
            MinHeight = 30,
            Padding = new Thickness(12, 2, 12, 2),
            FontSize = 12,
            Margin = new Thickness(0, 0, 6, 0)
        };
        button.Click += (_, _) =>
        {
            _filterAll = all;
            PaintFilter();
            ApplyFilter();
        };
        return button;
    }

    private void PaintFilter()
    {
        PaintFilterButton(_filterAllButton, _filterAll);
        PaintFilterButton(_filterDiffButton, !_filterAll);
    }

    private static void PaintFilterButton(Button button, bool active)
    {
        button.Background = active ? ChecklistUi.AccentBrush : ChecklistUi.FieldBg;
        button.Foreground = active ? Brushes.White : ChecklistUi.MutedBrush;
    }

    private void BuildTableHeader(Grid root)
    {
        var header = new Grid { Margin = new Thickness(12, 0, 12, 2) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(145) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(175) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(115) });
        AddHeaderCell(header, "Пункт", 0);
        AddHeaderCell(header, "При приёмке", 1);
        AddHeaderCell(header, "После ремонта", 2, divider: true);
        AddHeaderCell(header, "Итог", 3);
        Grid.SetRow(header, 4);
        root.Children.Add(header);
    }

    private static void AddHeaderCell(Grid grid, string text, int column, bool divider = false)
    {
        var cell = new TextBlock
        {
            Text = text,
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = ChecklistUi.MutedBrush,
            VerticalAlignment = VerticalAlignment.Center
        };
        // граница «было | стало» повторяется и в шапке таблицы
        FrameworkElement hosted = divider
            ? new Border
            {
                BorderBrush = ChecklistUi.LineBrush,
                BorderThickness = new Thickness(1, 0, 0, 0),
                Padding = new Thickness(10, 0, 0, 0),
                Margin = new Thickness(0, 0, 0, 0),
                Child = cell
            }
            : cell;
        Grid.SetColumn(hosted, column);
        grid.Children.Add(hosted);
    }

    private void BuildRows(Grid root)
    {
        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var stack = new StackPanel();
        scroll.Content = stack;
        Grid.SetRow(scroll, 5);
        root.Children.Add(scroll);

        var intakeById = _intake.Items.ToDictionary(item => item.Id, StringComparer.Ordinal);
        foreach (var group in _config.Groups)
        {
            var header = new TextBlock
            {
                Text = group.Title.ToUpperInvariant(),
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = ChecklistUi.MutedBrush,
                Margin = new Thickness(12, 10, 0, 2)
            };
            _groupHeaders[group.Id] = header;
            stack.Children.Add(header);
            foreach (var item in group.Items)
            {
                intakeById.TryGetValue(item.Id, out var intakeItem);
                var row = new FinalItemRow(this, item, group.Mandatory, intakeItem);
                _rows.Add(row);
                stack.Children.Add(row.Root);
            }
        }
    }

    private void BuildMasterComment(Grid root)
    {
        var panel = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        panel.Children.Add(new TextBlock
        {
            Text = "Комментарий мастера",
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = ChecklistUi.TextBrush
        });
        _masterCommentBox = ChecklistUi.Field();
        _masterCommentBox.AcceptsReturn = true;
        _masterCommentBox.TextWrapping = TextWrapping.Wrap;
        _masterCommentBox.MinHeight = 52;
        _masterCommentBox.MaxLength = 300;
        _masterCommentBox.VerticalContentAlignment = VerticalAlignment.Top;
        _masterCommentBox.TextChanged += (_, _) => SaveDraft();
        panel.Children.Add(ChecklistUi.WithPlaceholder(_masterCommentBox,
            "Что сделано: замена дисплея, замена АКБ… (перенесётся в итог заявки)"));
        Grid.SetRow(panel, 6);
        root.Children.Add(panel);
    }

    private void BuildFooter(Grid root)
    {
        _photoHint = new TextBlock
        {
            FontSize = 12,
            Foreground = ChecklistUi.WarnBrush,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 4, 0, 4),
            Visibility = Visibility.Collapsed
        };
        Grid.SetRow(_photoHint, 7);
        root.Children.Add(_photoHint);

        var footer = new Grid { Margin = new Thickness(0, 4, 0, 0) };
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // QR
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); // причина
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // завершить

        var photo = new Button
        {
            MinHeight = 42,
            Padding = new Thickness(14, 4, 14, 4),
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Background = ChecklistUi.CardBg,
            Foreground = ChecklistUi.TextBrush,
            BorderBrush = ChecklistUi.CardEdge,
            BorderThickness = new Thickness(1),
            ToolTip = "Загрузить фото и видео с телефона по QR-коду — файлы попадут в чат заявки и в папку заявки"
        };
        var photoContent = new StackPanel { Orientation = Orientation.Horizontal };
        photoContent.Children.Add(Ui.QrIcon(ChecklistUi.TextBrush));
        photoContent.Children.Add(new TextBlock
        {
            Text = "Фото и видео (QR)",
            Margin = new Thickness(8, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center
        });
        _photoCount = new TextBlock
        {
            Text = "",
            Margin = new Thickness(6, 0, 0, 0),
            Foreground = ChecklistUi.AccentBrush,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        };
        photoContent.Children.Add(_photoCount);
        photo.Content = photoContent;
        photo.Click += (_, _) => OpenPhotoUpload();
        footer.Children.Add(photo);

        _finishHint = new TextBlock
        {
            FontSize = 12,
            Foreground = ChecklistUi.MutedBrush,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(8, 0, 12, 0)
        };
        Grid.SetColumn(_finishHint, 1);
        footer.Children.Add(_finishHint);

        _finishButton = new Button
        {
            Content = "Завершить заявку",
            MinHeight = 42,
            Padding = new Thickness(18, 4, 18, 4),
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Background = ChecklistUi.AccentBrush,
            Foreground = Brushes.White,
            ToolTip = "Активна, когда нет пустых пунктов и у каждого нового дефекта есть комментарий (Ctrl+Enter)"
        };
        _finishButton.Click += (_, _) => TryFinish();
        Grid.SetColumn(_finishButton, 2);
        footer.Children.Add(_finishButton);

        Grid.SetRow(footer, 8);
        root.Children.Add(footer);
    }

    // ---------- Фото и видео через существующий QR-диалог, фаза after (ТЗ раздел 9) ----------

    private void OpenPhotoUpload()
    {
        var deliver = _deliverFactory();
        PhoneUploadWindow.ShowFor(this, "Проверка после ремонта · заявка " + _orderId, async (partPath, name) =>
        {
            var error = await deliver(partPath, name);
            if (error is null) RegisterMedia(name);
            return error;
        });
    }

    private void RegisterMedia(string fileName)
    {
        var extension = Path.GetExtension(fileName).ToLowerInvariant();
        if (VideoExtensions.Contains(extension)) _videos++;
        else _photos++;
        UpdatePhotoBadge();
        SaveDraft();
    }

    private void UpdatePhotoBadge()
    {
        var total = _photos + _videos;
        _photoCount.Text = total > 0 ? "(" + total + ")" : "";
        // Предупреждение без блокировки (ТЗ раздел 6): после ремонта меньше 2 фото
        if (_photos < 2)
        {
            _photoHint.Text = _photos == 0
                ? "Нет фото после ремонта. Рекомендуется не меньше 2 — завершить можно и без них, это напоминание."
                : "Фото после ремонта: 1 из рекомендуемых 2 — завершить можно и так, это напоминание.";
            _photoHint.Visibility = Visibility.Visible;
        }
        else
        {
            _photoHint.Visibility = Visibility.Collapsed;
        }
    }

    // ---------- Реакции и обновление ----------

    private void OnRowStateChanged(FinalItemRow row, ItemState state)
    {
        if (state == ItemState.Empty) _states.Remove(row.Config.Id);
        else _states[row.Config.Id] = state;
        row.RefreshLabel();
        // у «Нового дефекта» комментарий обязателен — поле раскрывается само (ТЗ раздел 7)
        if (row.Label == ComparisonLabel.NewDefect) row.ShowComment(true);
        RefreshAll();
        SaveDraft();
        // ✓/—: фокус сам переходит к следующему неотмеченному пункту. Это не только
        // ускоряет проход клавишами 1/2/3, но и не даёт фокусу остаться на строке,
        // которую фильтр «Только отличия» только что скрыл — иначе следующее нажатие
        // клавиши меняло отметку невидимого пункта (2.47)
        if (state is ItemState.Ok or ItemState.Na) FocusNextEmpty(row);
    }

    /// <summary>Фокус на следующий неотмеченный видимый пункт (по кругу).</summary>
    private void FocusNextEmpty(FinalItemRow current)
    {
        var index = _rows.IndexOf(current);
        if (index < 0) return;
        for (var step = 1; step <= _rows.Count; step++)
        {
            var row = _rows[(index + step) % _rows.Count];
            if (row.Triplet.State != ItemState.Empty) continue;
            if (row.Root.Visibility != Visibility.Visible) continue;
            row.Root.BringIntoView();
            row.Triplet.FocusOk();
            return;
        }
    }

    private void OnCommentChanged(string itemId, string text)
    {
        if (text.Trim().Length > 0) _comments[itemId] = text;
        else _comments.Remove(itemId);
        RefreshFinishState();
        SaveDraft();
    }

    private void ToggleComment(FinalItemRow row) => row.ShowComment(!row.CommentOpen);

    private void TogglePart(FinalItemRow row, string part)
    {
        if (!_failedParts.TryGetValue(row.Config.Id, out var parts))
        {
            parts = new List<string>();
            _failedParts[row.Config.Id] = parts;
        }
        if (!parts.Remove(part)) parts.Add(part);
        if (parts.Count == 0) _failedParts.Remove(row.Config.Id);
        row.PaintChips(_failedParts.TryGetValue(row.Config.Id, out var selected) ? selected : null);
        SaveDraft();
    }

    private void RefreshAll()
    {
        foreach (var row in _rows) row.RefreshLabel();
        ApplyFilter();
        RefreshBanner();
        RefreshFinishState();
        UpdatePhotoBadge();
    }

    /// <summary>Фильтр «Только отличия» (ТЗ раздел 9): видны неотмеченные пункты и пункты
    /// с меткой; совпавшие с приёмкой скрыты. «Диагностика» видна всегда.</summary>
    private void ApplyFilter()
    {
        foreach (var row in _rows)
        {
            var visible = _filterAll || row.IsDiag || row.Triplet.State == ItemState.Empty ||
                          row.Label != ComparisonLabel.None;
            row.Root.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        }
        var visibleGroups = _rows.Where(r => r.Root.Visibility == Visibility.Visible)
            .Select(r => r.GroupId).ToHashSet(StringComparer.Ordinal);
        // заголовок группы виден, если виден хотя бы один её пункт
        foreach (var (groupId, header) in _groupHeaders)
            header.Visibility = visibleGroups.Contains(groupId) ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RefreshBanner()
    {
        var withoutComment = _rows
            .Where(row => row.Label == ComparisonLabel.NewDefect &&
                          (!_comments.TryGetValue(row.Config.Id, out var text) || string.IsNullOrWhiteSpace(text)))
            .ToList();
        if (withoutComment.Count > 0)
        {
            _banner.Text = $"⚠ {withoutComment.Count} " + DefectWord(withoutComment.Count) +
                           " (было исправно → стало неисправно): нужен комментарий — " +
                           string.Join(", ", withoutComment.Select(row => row.Config.Title));
            _bannerHost.Visibility = Visibility.Visible;
        }
        else
        {
            _bannerHost.Visibility = Visibility.Collapsed;
        }
    }

    private static string DefectWord(int n) =>
        n % 10 == 1 && n % 100 != 11 ? "новый дефект" :
        n % 10 is >= 2 and <= 4 && n % 100 is < 10 or >= 20 ? "новых дефекта" : "новых дефектов";

    // ---------- Завершение ----------

    private int? Battery()
    {
        var text = _batteryBox.Text.Trim();
        if (text.Length == 0) return null;
        return int.TryParse(text, out var value) ? value : -1;
    }

    private ChecklistResult BuildResult() => new()
    {
        OrderId = _orderId,
        Phase = ChecklistPhaseNames.Final,
        SavedAt = DateTimeOffset.Now,
        Master = ChecklistService.MasterName,
        Device = new ChecklistDevice
        {
            Model = _intake.Device.Model,
            Color = _intake.Device.Color,
            Memory = _intake.Device.Memory,
            Imei = _intake.Device.Imei,
            BatteryPercent = Battery() is int b and >= 1 and <= 100 ? b : null,
            // датчики влаги выбираются именно на этом этапе, перед выдачей (2.47)
            LiquidIndicator = _liquidName,
            Accessories = _intake.Device.Accessories
        },
        Items = ChecklistRules.BuildItems(_config, _states, _comments, _failedParts),
        MasterComment = _masterCommentBox.Text.Trim().Length > 0 ? _masterCommentBox.Text.Trim() : null,
        MediaCount = new ChecklistMediaCount { Photos = _photos, Videos = _videos }
    };

    private void RefreshFinishState()
    {
        var reason = ChecklistComparison.FinalBlockReason(_intake, BuildResult());
        var battery = Battery();
        if (battery == -1) reason = "Ёмкость АКБ — целое число от 1 до 100 (или оставьте поле пустым)";
        _finishButton.IsEnabled = reason is null;
        _finishHint.Text = reason ?? "";
    }

    private void TryFinish()
    {
        var result = BuildResult();
        if (ChecklistComparison.FinalBlockReason(_intake, result) is not null || Battery() == -1)
        {
            RefreshFinishState();
            return;
        }
        ChecklistService.SaveResult(result);
        ChecklistService.DeleteDraft(_orderId, ChecklistPhaseNames.Final);
        AppLog.Info("Чеклист после ремонта сохранён: " + _orderId);
        _saved(result);
        Close();
    }

    // ---------- Черновик ----------

    private void SaveDraft()
    {
        if (_loading) return;
        _draftDirty = true;
        _draftDebounce.Stop();
        _draftDebounce.Start();
    }

    /// <summary>Запись черновика на диск (после паузы ввода или при закрытии окна).</summary>
    private void SaveDraftNow()
    {
        if (_loading || !_draftDirty) return;
        _draftDirty = false;
        ChecklistService.SaveDraft(BuildResult());
    }

    private void LoadDraft()
    {
        _loading = true;
        try
        {
            var data = ChecklistService.LoadDraftOrResult(_orderId, ChecklistPhaseNames.Final);
            if (data is not null)
            {
                foreach (var item in data.Items)
                {
                    var state = item.StateValue();
                    if (state != ItemState.Empty) _states[item.Id] = state;
                    if (!string.IsNullOrWhiteSpace(item.Comment)) _comments[item.Id] = item.Comment!;
                    if (item.FailedParts is { Count: > 0 } failed) _failedParts[item.Id] = failed;
                }
                _photos = data.MediaCount.Photos;
                _videos = data.MediaCount.Videos;
                _batteryBox.Text = data.Device.BatteryPercent?.ToString() ?? "";
                _masterCommentBox.Text = data.MasterComment ?? "";
                // восстановить выбор датчиков влаги из черновика
                if (data.Device.LiquidIndicator is LiquidIndicatorNames.NotOpened
                        or LiquidIndicatorNames.Clean or LiquidIndicatorNames.Triggered)
                    _liquidName = data.Device.LiquidIndicator;
            }
            else if (_intake.Device.LiquidIndicator is LiquidIndicatorNames.Clean or LiquidIndicatorNames.Triggered)
            {
                // приёмки 2.46 уже содержали статус датчиков — подставляем его как начальный
                _liquidName = _intake.Device.LiquidIndicator;
            }
            PaintLiquid();
            foreach (var row in _rows) row.SyncFromStates(_states);
        }
        finally
        {
            _loading = false;
        }
    }

    // ---------- Клавиатура: 1/2/3 — отметки, Ctrl+Enter — завершить ----------

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            TryFinish();
            e.Handled = true;
            return;
        }
        if (Keyboard.FocusedElement is TextBox) return;
        ItemState? pick = e.Key switch
        {
            Key.D1 or Key.NumPad1 => ItemState.Ok,
            Key.D2 or Key.NumPad2 => ItemState.Bad,
            Key.D3 or Key.NumPad3 => ItemState.Na,
            _ => null
        };
        if (pick is null) return;
        var row = FocusedRow();
        if (row is null) return;
        row.Triplet.Set(row.Triplet.State == pick.Value ? ItemState.Empty : pick.Value, notify: true);
        e.Handled = true;
    }

    private FinalItemRow? FocusedRow()
    {
        var focused = Keyboard.FocusedElement as DependencyObject;
        while (focused is not null)
        {
            if (focused is FrameworkElement { Tag: FinalItemRow row }) return row;
            focused = VisualTreeHelper.GetParent(focused) ?? (focused as FrameworkElement)?.Parent;
        }
        return null;
    }

    // ---------- Строка пункта: приёмка (только чтение) | после ремонта | итог ----------

    private sealed class FinalItemRow
    {
        private readonly ChecklistFinalWindow _window;
        public readonly ChecklistItemConfig Config;
        public readonly string GroupId;
        public readonly bool IsDiag;
        public readonly StateTriplet Triplet;
        public readonly Border Root;
        public ItemState IntakeState { get; }
        public ComparisonLabel Label { get; private set; }
        private readonly TextBlock _labelText;
        private readonly TextBox _commentBox;
        private readonly Border _commentHost;
        private readonly WrapPanel? _chips;
        private readonly Dictionary<string, Button> _chipButtons = new(StringComparer.Ordinal);
        private bool _commentOpen;

        public bool CommentOpen => _commentOpen;

        public FinalItemRow(ChecklistFinalWindow window, ChecklistItemConfig config, bool isDiag,
            ChecklistItemResult? intakeItem)
        {
            _window = window;
            Config = config;
            GroupId = config.Id.Split('.')[0];
            IsDiag = isDiag;
            IntakeState = intakeItem?.StateValue() ?? ItemState.Empty;

            Root = new Border
            {
                Padding = new Thickness(12, 7, 12, 7),
                BorderBrush = ChecklistUi.LineBrush,
                BorderThickness = new Thickness(0, 0, 0, 1),
                Tag = this
            };
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(145) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(175) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(115) });
            // ДВЕ строки обязательно: строка пункта + строка чипов/комментария.
            // Без второй строки комментарий наползал на кнопки и прятал их (2.47)
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Root.Child = grid;

            var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var titleLine = new StackPanel { Orientation = Orientation.Horizontal };
            titleLine.Children.Add(new TextBlock
            {
                Text = config.Title,
                FontSize = 13,
                Foreground = ChecklistUi.TextBrush,
                VerticalAlignment = VerticalAlignment.Center
            });
            if (config.Info.Length > 0)
            {
                titleLine.Children.Add(new Border
                {
                    Width = 16,
                    Height = 16,
                    CornerRadius = new CornerRadius(8),
                    BorderBrush = ChecklistUi.MutedBrush,
                    BorderThickness = new Thickness(1),
                    Margin = new Thickness(6, 0, 0, 0),
                    ToolTip = config.Info,
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = new TextBlock
                    {
                        Text = "i",
                        FontSize = 10.5,
                        FontStyle = FontStyles.Italic,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = ChecklistUi.MutedBrush,
                        HorizontalAlignment = HorizontalAlignment.Center
                    }
                });
            }
            texts.Children.Add(titleLine);
            // Подсказка; у журналов сбоев — напоминание про записи новее приёмки (ТЗ раздел 9)
            var hint = config.Hint;
            if (config.Id == "diag.crash")
                hint = (hint.Length > 0 ? hint + " " : "") + "После ремонта учитываются только записи новее приёмки (" +
                       window._intake.SavedAt.ToLocalTime().ToString("dd.MM.yyyy HH:mm") + ").";
            if (hint.Length > 0)
                texts.Children.Add(new TextBlock
                {
                    Text = hint,
                    FontSize = 11,
                    Foreground = ChecklistUi.MutedBrush,
                    TextWrapping = TextWrapping.Wrap
                });
            // комментарий приёмки — только для чтения (ТЗ раздел 9)
            if (intakeItem is not null && !string.IsNullOrWhiteSpace(intakeItem.Comment))
                texts.Children.Add(new TextBlock
                {
                    Text = "Приёмка: " + intakeItem.Comment,
                    FontSize = 11,
                    FontStyle = FontStyles.Italic,
                    Foreground = ChecklistUi.MutedBrush,
                    TextWrapping = TextWrapping.Wrap
                });
            if (intakeItem?.FailedParts is { Count: > 0 } intakeParts)
                texts.Children.Add(new TextBlock
                {
                    Text = "Приёмка, части: " + string.Join(", ", intakeParts),
                    FontSize = 11,
                    FontStyle = FontStyles.Italic,
                    Foreground = ChecklistUi.MutedBrush,
                    TextWrapping = TextWrapping.Wrap
                });
            grid.Children.Add(texts);

            // колонка «При приёмке»: значок состояния, только чтение
            var intakeTriplet = new StateTriplet { NaAllowed = true };
            intakeTriplet.Set(IntakeState, notify: false);
            intakeTriplet.Element.IsHitTestVisible = false;
            intakeTriplet.Element.ToolTip = "Отметка приёмки — только для чтения";
            var intakeHost = new Border
            {
                VerticalAlignment = VerticalAlignment.Center,
                Child = intakeTriplet.Element
            };
            Grid.SetColumn(intakeHost, 1);
            grid.Children.Add(intakeHost);

            // колонка «После ремонта»: редактируется
            Triplet = new StateTriplet { NaAllowed = config.AllowNa };
            Triplet.Changed += state => window.OnRowStateChanged(this, state);
            var finalHost = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center
            };
            var commentButton = new Button
            {
                Content = ChecklistUi.Icon(ChecklistUi.IconComment, 14),
                MinWidth = 28,
                MinHeight = 30,
                Padding = new Thickness(3),
                Background = Brushes.Transparent,
                Margin = new Thickness(0, 0, 4, 0),
                ToolTip = "Комментарий к пункту"
            };
            commentButton.Click += (_, _) => window.ToggleComment(this);
            finalHost.Children.Add(commentButton);
            finalHost.Children.Add(Triplet.Element);
            // Вертикальная граница «было | стало»: колонка «После ремонта»
            // визуально отделена от колонки приёмки (2.47)
            var finalDivider = new Border
            {
                BorderBrush = ChecklistUi.LineBrush,
                BorderThickness = new Thickness(1, 0, 0, 0),
                Padding = new Thickness(10, 0, 0, 0),
                Margin = new Thickness(0, 2, 0, 2),
                Child = finalHost
            };
            Grid.SetColumn(finalDivider, 2);
            grid.Children.Add(finalDivider);

            _labelText = new TextBlock
            {
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(_labelText, 3);
            grid.Children.Add(_labelText);

            // чипы частей при ✕ (составные пункты)
            if (config.HasParts)
            {
                _chips = new WrapPanel { Margin = new Thickness(0, 4, 0, 0), Visibility = Visibility.Collapsed };
                foreach (var part in config.Parts!)
                {
                    var chip = new Button
                    {
                        Content = part,
                        MinHeight = 24,
                        Padding = new Thickness(10, 1, 10, 1),
                        FontSize = 11.5,
                        Margin = new Thickness(0, 0, 6, 4)
                    };
                    var partName = part;
                    chip.Click += (_, _) => window.TogglePart(this, partName);
                    _chipButtons[part] = chip;
                    _chips.Children.Add(chip);
                }
            }

            // комментарий «после» (обязателен у «Нового дефекта»)
            _commentBox = ChecklistUi.Field();
            _commentBox.TextChanged += (_, _) => window.OnCommentChanged(config.Id, _commentBox.Text);
            // Esc сворачивает поле комментария и возвращает фокус на кнопки пункта
            _commentBox.KeyDown += (_, e) =>
            {
                if (e.Key != Key.Escape) return;
                ShowComment(false);
                Triplet.FocusOk();
                e.Handled = true;
            };
            _commentHost = new Border
            {
                Visibility = Visibility.Collapsed,
                Margin = new Thickness(0, 4, 0, 2),
                Child = ChecklistUi.WithPlaceholder(_commentBox,
                    config.CommentHint.Length > 0 ? config.CommentHint : "Комментарий…")
            };

            // вторая строка таблицы: чипы + комментарий на всю ширину
            var extra = new StackPanel();
            if (_chips is not null) extra.Children.Add(_chips);
            extra.Children.Add(_commentHost);
            Grid.SetRow(extra, 1);
            Grid.SetColumnSpan(extra, 4);
            grid.Children.Add(extra);
        }

        /// <summary>Метка итога по таблице раздела 7 ТЗ; цвет дополняет слово, не заменяет его.</summary>
        public void RefreshLabel()
        {
            Label = ChecklistComparison.Compare(IntakeState, Triplet.State);
            _labelText.Text = ChecklistComparison.Title(Label);
            _labelText.Foreground = Label switch
            {
                ComparisonLabel.Fixed => ChecklistUi.OkBrush,
                ComparisonLabel.NewDefect => ChecklistUi.BadBrush,
                ComparisonLabel.NotFixed => ChecklistUi.WarnBrush,
                _ => ChecklistUi.MutedBrush
            };
            ShowChips(Triplet.State == ItemState.Bad && Config.HasParts);
        }

        public void ShowChips(bool show)
        {
            if (_chips is not null) _chips.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        }

        public void ShowComment(bool show, bool focus = true)
        {
            _commentOpen = show;
            _commentHost.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (show && focus)
            {
                _commentBox.Focus();
                // Прокрутить к раскрывшемуся полю после перекомпоновки (2.48)
                _commentHost.Dispatcher.BeginInvoke(DispatcherPriority.Loaded,
                    () => _commentHost.BringIntoView());
            }
        }

        public void SyncFromStates(IReadOnlyDictionary<string, ItemState> states)
        {
            var state = ChecklistRules.StateOf(states, Config.Id);
            Triplet.Set(state, notify: false);
            if (_window._failedParts.TryGetValue(Config.Id, out var selected)) PaintChips(selected);
            var comment = _window._comments.TryGetValue(Config.Id, out var saved) ? saved : "";
            if (_commentBox.Text != comment) _commentBox.Text = comment;
            RefreshLabel();
            if (Label == ComparisonLabel.NewDefect || comment.Length > 0) ShowComment(true, focus: false);
        }

        public void PaintChips(IReadOnlyCollection<string>? selected)
        {
            foreach (var (part, chip) in _chipButtons)
            {
                var active = selected is not null && selected.Contains(part);
                chip.Background = active ? ChecklistUi.BadBrush : ChecklistUi.FieldBg;
                chip.Foreground = active ? Brushes.White : ChecklistUi.MutedBrush;
            }
        }
    }
}
