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
using ServisLegko.Core;
using ServisLegko.Core.Checklist;

namespace RepairAlert;

/// <summary>
/// Окно «Приёмка устройства» (модуль «Чеклист iPhone», 2.46): 18 пунктов в 7 группах,
/// блок «Диагностика» по порядку, составные пункты с чипами частей, шапка устройства
/// (АКБ, датчики влаги, комплектность), фото/видео через существующий QR-диалог,
/// черновик после каждого изменения. Открывается автоматически после «Принять»
/// и кнопкой «Приёмка устройства» в карточке заявки. Отправка менеджеру — шаг 4.
/// Правила (кто обязателен, что блокирует сохранение) — в ServisLegko.Core, здесь только UI.
/// </summary>
internal sealed class ChecklistIntakeWindow : BaseWindow
{
    // Бейдж «Фото и видео» и mediaCount: видео по расширению, всё прочее — фото (как в ТЗ)
    private static readonly string[] VideoExtensions = { ".mov", ".mp4", ".m4v", ".avi", ".mkv", ".3gp" };

    private readonly ChecklistConfig _config;
    private readonly string _orderId;
    private readonly Func<Func<string, string, Task<string?>>> _deliverFactory;
    private readonly Action<ChecklistResult> _saved;

    private readonly Dictionary<string, ItemState> _states = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _comments = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<string>> _failedParts = new(StringComparer.Ordinal);
    private readonly List<ItemRow> _rows = new();
    private readonly List<GroupSection> _sections = new();
    private bool _diagWasComplete;
    private bool _loading;
    // Черновик на диск — с задержкой 400 мс (2.48): не писать файл на каждый символ
    private readonly DispatcherTimer _draftDebounce = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private bool _draftDirty;

    private TextBlock _progressText = null!;
    private ProgressBar _progressBar = null!;
    private Button _saveButton = null!;
    private TextBlock _saveHint = null!;
    private TextBlock _photoHint = null!;
    private TextBlock _photoCount = null!;

    private readonly string _modelFromJob;
    private readonly string _imeiFromJob;
    private readonly string _passwordFromJob;
    private TextBox? _modelBox;      // null — модель пришла из заявки и показана текстом
    private TextBox? _imeiBox;       // null — IMEI из заявки
    private TextBox _batteryBox = null!;
    private Button _simPresent = null!;
    private Button _simAbsent = null!;
    private string _simTray = "";    // "" | "SIM-лоток есть" | "SIM-лотка нет (только eSIM)"
    // Приёмка 2.47: только ВНЕШНИЕ признаки влаги; статус самих датчиков
    // («не разбирался / не сработали / сработали») выбирается перед выдачей
    private Button _signsYes = null!;
    private Button _signsNo = null!;
    private string _signs = "";      // "" | "signs" | "noSigns" (LiquidIndicatorNames)
    private int _photos;
    private int _videos;

    /// <param name="deliverFactory">вызывается при каждом открытии QR-окна и возвращает
    /// делегат доставки файла (путь, имя) → null при успехе / текст ошибки; файлы уходят
    /// в чат заявки с меткой фазы в номере пачки.</param>
    /// <param name="onSaved">вызывается после «Сохранить и начать ремонт» с готовым результатом.</param>
    public ChecklistIntakeWindow(
        string orderId,
        string modelFromJob,
        string imeiFromJob,
        string passwordFromJob,
        Func<Func<string, string, Task<string?>>> deliverFactory,
        Action<ChecklistResult> onSaved)
    {
        _config = ChecklistService.Config;
        _orderId = orderId;
        _modelFromJob = modelFromJob.Trim();
        _imeiFromJob = imeiFromJob.Trim();
        _passwordFromJob = passwordFromJob.Trim();
        _deliverFactory = deliverFactory;
        _saved = onSaved;

        Ui.Prepare(this, "Приёмка устройства · Заявка " + orderId, 980, 780, 900, 700);
        ResizeMode = ResizeMode.CanResize;
        // Окна чеклиста всегда светлые (ТЗ раздел 8) — независимо от темы программы
        Background = ChecklistUi.Bg;
        Foreground = ChecklistUi.TextBrush;

        var root = new Grid { Margin = new Thickness(22, 16, 22, 14) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // заголовок + «…»
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // шапка устройства
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // прогресс
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // группы
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // предупреждение о фото
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // подвал
        Content = root;

        BuildTitleRow(root);
        BuildDeviceCard(root);
        BuildProgress(root);
        BuildGroups(root);
        BuildFooter(root);

        LoadDraftOrResult();
        RefreshAll();
        ExpandFirstIncomplete();

        _draftDebounce.Tick += (_, _) => { _draftDebounce.Stop(); SaveDraftNow(); };
        // Закрытие окна: недописанный по таймеру черновик сохраняем сразу, чтобы не потерять
        Closed += (_, _) => { _draftDebounce.Stop(); SaveDraftNow(); };
    }

    // ---------- Заголовок и меню «…» ----------

    private void BuildTitleRow(Grid root)
    {
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var stack = new StackPanel();
        stack.Children.Add(new TextBlock
        {
            Text = "Приёмка устройства",
            FontSize = 20,
            FontWeight = FontWeights.SemiBold,
            Foreground = ChecklistUi.TextBrush
        });
        stack.Children.Add(ChecklistUi.MutedText(
            "Заявка " + _orderId + " · черновик сохраняется автоматически · клавиши 1/2/3 — отметки, Ctrl+Enter — сохранить", 12));
        row.Children.Add(stack);

        var more = new Button
        {
            Content = new TextBlock { Text = "…", FontSize = 18, FontWeight = FontWeights.Bold },
            MinWidth = 40,
            MinHeight = 32,
            Padding = new Thickness(8, 0, 8, 0),
            Background = ChecklistUi.FieldBg,
            Foreground = ChecklistUi.MutedBrush,
            ToolTip = "Дополнительные действия",
            VerticalAlignment = VerticalAlignment.Top
        };
        more.Click += (_, _) =>
        {
            var menu = new ContextMenu();
            var dead = new MenuItem { Header = "Устройство не включается" };
            dead.Click += (_, _) => ApplyDeviceDead();
            menu.Items.Add(dead);
            menu.PlacementTarget = more;
            menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
            menu.IsOpen = true;
        };
        Grid.SetColumn(more, 1);
        row.Children.Add(more);
        root.Children.Add(row);
    }

    // ---------- Шапка устройства (ТЗ раздел 5) ----------

    private void BuildDeviceCard(Grid root)
    {
        var card = new Border
        {
            Background = ChecklistUi.CardBg,
            BorderBrush = ChecklistUi.CardEdge,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(16, 10, 16, 10),
            Margin = new Thickness(0, 10, 0, 10),
            SnapsToDevicePixels = true
        };
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // модель
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // IMEI
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // пароль / графический ключ
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // АКБ / признаки влаги
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // SIM-лоток
        card.Child = grid;

        // Модель: из заявки текстом (цвет и память пишет менеджер в поле «Устройство»
        // заявки — мастер их не вводит); если пусто — ввод вручную (ТЗ раздел 5)
        if (_modelFromJob.Length > 0)
        {
            grid.Children.Add(new TextBlock
            {
                Text = _modelFromJob,
                FontSize = 17,
                FontWeight = FontWeights.SemiBold,
                Foreground = ChecklistUi.TextBrush,
                Margin = new Thickness(0, 0, 0, 2)
            });
        }
        else
        {
            _modelBox = ChecklistUi.Field();
            _modelBox.TextChanged += (_, _) => SaveDraft();
            grid.Children.Add(Labeled("Модель", ChecklistUi.WithPlaceholder(_modelBox, "например, iPhone 14 Pro")));
        }

        if (_imeiFromJob.Length > 0)
        {
            var imeiText = new TextBlock
            {
                Text = _imeiFromJob,
                FontSize = 13,
                Foreground = ChecklistUi.TextBrush,
                MinHeight = 34,
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.Wrap
            };
            var p = Labeled("IMEI / серийный номер", imeiText);
            Grid.SetRow(p, 1);
            grid.Children.Add(p);
        }
        else
        {
            _imeiBox = ChecklistUi.Field();
            _imeiBox.TextChanged += (_, _) => SaveDraft();
            var p = Labeled("IMEI / серийный номер", _imeiBox);
            Grid.SetRow(p, 1);
            grid.Children.Add(p);
        }

        // Пароль / графический ключ из заявки — крупно, чтобы мастер сразу
        // разблокировал устройство и проверил все узлы (2.47)
        if (_passwordFromJob.Length > 0)
        {
            var passwordBlock = BuildPasswordBlock();
            Grid.SetRow(passwordBlock, 2);
            grid.Children.Add(passwordBlock);
        }

        var row3 = new Grid();
        row3.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row3.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
        _batteryBox = ChecklistUi.Field();
        _batteryBox.MaxLength = 3;
        _batteryBox.ToolTip = "Целое число от 1 до 100. Пусто — если измерить нельзя.";
        _batteryBox.TextChanged += (_, _) =>
        {
            RefreshSaveState();
            SaveDraft();
        };
        row3.Children.Add(Labeled("Ёмкость АКБ, %", _batteryBox));
        // На приёмке — только внешние признаки влаги (потёки, окислы в разъёмах);
        // статус датчиков выбирается в проверке после ремонта (2.47)
        var signsPanel = new StackPanel { Margin = new Thickness(0, 4, 0, 2) };
        signsPanel.Children.Add(ChecklistUi.MutedText("Внешние признаки попадания влаги", 11));
        var signsButtons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 0) };
        _signsYes = SignsButton("Есть", LiquidIndicatorNames.Signs);
        _signsNo = SignsButton("Нет", LiquidIndicatorNames.NoSigns);
        signsButtons.Children.Add(_signsYes);
        signsButtons.Children.Add(_signsNo);
        signsPanel.Children.Add(signsButtons);
        Grid.SetColumn(signsPanel, 1);
        row3.Children.Add(signsPanel);
        Grid.SetRow(row3, 3);
        grid.Children.Add(row3);

        // SIM-лоток вместо свободной «Комплектности»: что проверяем на приёмке —
        // есть ли физический лоток (модели для США — только eSIM, лотка нет)
        var simPanel = new StackPanel { Margin = new Thickness(0, 4, 0, 2) };
        simPanel.Children.Add(ChecklistUi.MutedText("SIM-лоток", 11));
        var simButtons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 0) };
        _simPresent = SimButton("Есть", "SIM-лоток есть");
        _simAbsent = SimButton("Нет (только eSIM)", "SIM-лотка нет (только eSIM)");
        simButtons.Children.Add(_simPresent);
        simButtons.Children.Add(_simAbsent);
        simPanel.Children.Add(simButtons);
        var simLabeled = simPanel;
        Grid.SetRow(simLabeled, 4);
        grid.Children.Add(simLabeled);

        Grid.SetRow(card, 1);
        root.Children.Add(card);
        PaintSigns();
        PaintSim();
    }

    /// <summary>Крупный блок доступа к устройству: цифровой пароль текстом,
    /// графический ключ — картинкой на сетке 3×3 со стрелками (2.47).</summary>
    private FrameworkElement BuildPasswordBlock()
    {
        if (PatternLockCode.TryParse(_passwordFromJob, out var dots))
        {
            var patternPanel = new StackPanel { Margin = new Thickness(0, 6, 0, 2) };
            patternPanel.Children.Add(ChecklistUi.MutedText("Графический ключ Android", 11));
            var patternRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
            patternRow.Children.Add(PatternLockDrawing.Build(dots, 132,
                ChecklistUi.MutedBrush, ChecklistUi.AccentBrush, ChecklistUi.AccentBrush));
            patternRow.Children.Add(new TextBlock
            {
                Text = string.Join(" → ", dots),
                FontSize = 16,
                FontWeight = FontWeights.SemiBold,
                Foreground = ChecklistUi.TextBrush,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(16, 0, 0, 0)
            });
            patternPanel.Children.Add(patternRow);
            return patternPanel;
        }
        var panel = new StackPanel { Margin = new Thickness(0, 6, 0, 2) };
        panel.Children.Add(ChecklistUi.MutedText("Пароль от устройства", 11));
        panel.Children.Add(new TextBlock
        {
            Text = _passwordFromJob,
            FontSize = 24,
            FontWeight = FontWeights.Bold,
            Foreground = ChecklistUi.TextBrush
        });
        return panel;
    }

    private Button SimButton(string text, string value)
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
            // повторное нажатие снимает выбор
            _simTray = _simTray == value ? "" : value;
            PaintSim();
            SaveDraft();
        };
        return button;
    }

    private void PaintSim()
    {
        PaintChoiceButton(_simPresent, _simTray == "SIM-лоток есть");
        PaintChoiceButton(_simAbsent, _simTray == "SIM-лотка нет (только eSIM)");
    }

    private static void PaintChoiceButton(Button button, bool active)
    {
        button.Background = active ? ChecklistUi.AccentBrush : ChecklistUi.FieldBg;
        button.Foreground = active ? Brushes.White : ChecklistUi.MutedBrush;
    }

    /// <summary>Кнопка выбора признаков влаги; повторное нажатие снимает выбор.</summary>
    private Button SignsButton(string text, string value)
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
            _signs = _signs == value ? "" : value;
            PaintSigns();
            SaveDraft();
        };
        return button;
    }

    private void PaintSigns()
    {
        // «Есть» — оранжевая (признак, ещё не приговор: датчики смотрят перед выдачей),
        // «Нет» — зелёная
        PaintSignsButton(_signsYes, _signs == LiquidIndicatorNames.Signs, ChecklistUi.WarnBrush);
        PaintSignsButton(_signsNo, _signs == LiquidIndicatorNames.NoSigns, ChecklistUi.OkBrush);
    }

    private static void PaintSignsButton(Button button, bool active, Brush activeBrush)
    {
        button.Background = active ? activeBrush : ChecklistUi.FieldBg;
        button.Foreground = active ? Brushes.White : ChecklistUi.MutedBrush;
    }

    private static StackPanel Labeled(string label, UIElement field)
    {
        var panel = new StackPanel { Margin = new Thickness(0, 4, 12, 2) };
        panel.Children.Add(ChecklistUi.MutedText(label, 11));
        panel.Children.Add(field);
        return panel;
    }

    // ---------- Прогресс ----------

    private void BuildProgress(Grid root)
    {
        var row = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _progressText = new TextBlock
        {
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = ChecklistUi.TextBrush,
            VerticalAlignment = VerticalAlignment.Center
        };
        row.Children.Add(_progressText);
        var total = _config.AllItems().Count();
        _progressBar = new ProgressBar
        {
            Minimum = 0,
            Maximum = total,
            Height = 6,
            Margin = new Thickness(12, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Background = ChecklistUi.FieldBg,
            Foreground = ChecklistUi.AccentBrush,
            BorderThickness = new Thickness(0)
        };
        Grid.SetColumn(_progressBar, 1);
        row.Children.Add(_progressBar);
        Grid.SetRow(row, 2);
        root.Children.Add(row);
    }

    // ---------- Группы пунктов ----------

    private void BuildGroups(Grid root)
    {
        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var stack = new StackPanel();
        scroll.Content = stack;
        Grid.SetRow(scroll, 3);
        root.Children.Add(scroll);

        foreach (var group in _config.Groups)
        {
            var section = new GroupSection(this, group);
            _sections.Add(section);
            stack.Children.Add(section.Card);
        }
    }

    // ---------- Подвал: фото (QR), «Заполнить позже», сохранение ----------

    private void BuildFooter(Grid root)
    {
        _photoHint = new TextBlock
        {
            FontSize = 12,
            Foreground = ChecklistUi.WarnBrush,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 2, 0, 6),
            Visibility = Visibility.Collapsed
        };
        Grid.SetRow(_photoHint, 4);
        root.Children.Add(_photoHint);

        var footer = new Grid { Margin = new Thickness(0, 4, 0, 0) };
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // QR
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // заполнить позже
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); // причина
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // сохранить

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

        var later = new Button
        {
            Content = "Заполнить позже",
            MinHeight = 42,
            Padding = new Thickness(12, 4, 12, 4),
            FontSize = 13,
            Background = Brushes.Transparent,
            Foreground = ChecklistUi.MutedBrush,
            Margin = new Thickness(4, 0, 0, 0),
            ToolTip = "Черновик сохранится. В карточке заявки останется метка «Чеклист приёмки не заполнен»."
        };
        later.Click += (_, _) => Close();
        Grid.SetColumn(later, 1);
        footer.Children.Add(later);

        _saveHint = new TextBlock
        {
            FontSize = 12,
            Foreground = ChecklistUi.MutedBrush,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(8, 0, 12, 0)
        };
        Grid.SetColumn(_saveHint, 2);
        footer.Children.Add(_saveHint);

        _saveButton = new Button
        {
            Content = "Сохранить и начать ремонт",
            MinHeight = 42,
            Padding = new Thickness(18, 4, 18, 4),
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Background = ChecklistUi.AccentBrush,
            Foreground = Brushes.White,
            ToolTip = "Активна, когда отмечены все 18 пунктов (Ctrl+Enter)"
        };
        _saveButton.Click += (_, _) => TrySave();
        Grid.SetColumn(_saveButton, 3);
        footer.Children.Add(_saveButton);

        Grid.SetRow(footer, 5);
        root.Children.Add(footer);
    }

    // ---------- Фото и видео через существующий QR-диалог (ТЗ раздел 8) ----------

    private void OpenPhotoUpload()
    {
        var deliver = _deliverFactory();
        PhoneUploadWindow.ShowFor(this, "Чеклист приёмки · заявка " + _orderId, async (partPath, name) =>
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
        // Предупреждение без блокировки (ТЗ раздел 6): на приёмке меньше 4 фото
        if (_photos < 4)
        {
            _photoHint.Text = _photos == 0
                ? "Нет фото приёмки. Рекомендуется не меньше 4 — сохранить можно и без них, это напоминание."
                : $"Фото приёмки: {_photos} из рекомендуемых 4 — сохранить можно и так, это напоминание.";
            _photoHint.Visibility = Visibility.Visible;
        }
        else
        {
            _photoHint.Visibility = Visibility.Collapsed;
        }
    }

    // ---------- Реакции на изменения ----------

    private void OnRowStateChanged(ItemRow row, ItemState state)
    {
        if (state == ItemState.Empty) _states.Remove(row.Config.Id);
        else _states[row.Config.Id] = state;
        // при ✕ раскрываются чипы частей и комментарий (ТЗ раздел 6)
        row.ShowChips(state == ItemState.Bad && row.Config.HasParts);
        if (state == ItemState.Bad) row.ShowComment(true);
        RefreshAll();
        SaveDraft();
        // ✓/—: фокус сам переходит к следующему неотмеченному пункту — мастер
        // проходит чеклист клавишами 1/2/3 без мыши. При ✕ фокус остаётся
        // в только что открывшемся комментарии.
        if (state is ItemState.Ok or ItemState.Na) FocusNextEmpty(row);
    }

    /// <summary>Фокус на следующий неотмеченный доступный пункт; если он в другой
    /// группе — аккордеон сам переключается на неё.</summary>
    private void FocusNextEmpty(ItemRow current)
    {
        var index = _rows.IndexOf(current);
        if (index < 0) return;
        for (var step = 1; step <= _rows.Count; step++)
        {
            var row = _rows[(index + step) % _rows.Count];
            if (ChecklistRules.StateOf(_states, row.Config.Id) != ItemState.Empty) continue;
            if (!row.Triplet.IsEnabled) continue;
            var section = _sections.FirstOrDefault(s => s.Config.Items.Contains(row.Config));
            if (section is null) continue;
            if (!section.Expanded)
            {
                foreach (var s in _sections) s.SetExpanded(false);
                section.SetExpanded(true);
            }
            row.Root.BringIntoView();
            row.Triplet.FocusOk();
            return;
        }
    }

    private void OnCommentChanged(string itemId, string text)
    {
        if (text.Trim().Length > 0) _comments[itemId] = text;
        else _comments.Remove(itemId);
        SaveDraft();
    }

    private void ToggleComment(ItemRow row) => row.ShowComment(!row.CommentOpen);

    private void TogglePart(ItemRow row, string part)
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

    private void ApplyAllOk(GroupSection section)
    {
        if (!ChecklistRules.ApplyAllOk(section.Config, _states)) return;
        foreach (var row in _rows.Where(r => section.Config.Items.Contains(r.Config)))
            row.SyncFromStates(_states, openCommentOnBad: false);
        RefreshAll();
        SaveDraft();
    }

    /// <summary>«Устройство не включается» (ТЗ раздел 6): diag.reboot = ✕, остальная
    /// диагностика и функциональные пункты = —; внешний вид мастер отмечает вручную.</summary>
    private void ApplyDeviceDead()
    {
        if (_states.Count > 0 && MessageBox.Show(this,
                "Отметки всех функциональных пунктов будут заменены на «— Не проверить», «Перезагрузка» — на «✕ Неисправно». «Внешний вид» останется как есть — его мастер отмечает вручную.\n\nПродолжить?",
                "Устройство не включается", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;
        ChecklistRules.ApplyDeviceDead(_config, _states);
        foreach (var row in _rows) row.SyncFromStates(_states, openCommentOnBad: false);
        RefreshAll();
        SaveDraft();
    }

    private void ToggleSection(GroupSection section)
    {
        // аккордеон: открытая группа одна — список из 18 пунктов не превращается в простыню
        var expand = !section.Expanded;
        foreach (var s in _sections) s.SetExpanded(false);
        if (expand) section.SetExpanded(true);
    }

    private void ExpandFirstIncomplete()
    {
        var target = _sections.FirstOrDefault(s =>
                         s.Config.Items.Any(i => ChecklistRules.StateOf(_states, i.Id) == ItemState.Empty))
                     ?? _sections.FirstOrDefault();
        foreach (var s in _sections) s.SetExpanded(ReferenceEquals(s, target));
    }

    private void RefreshAll()
    {
        // доступность пунктов: диагностика по порядку, остальные группы — после неё (ТЗ раздел 6)
        foreach (var row in _rows)
            row.SetEnabled(ChecklistRules.IsItemEnabled(_config, _states, row.Config));
        foreach (var section in _sections)
            section.Refresh(_config, _states);
        // диагностика только что заполнена — раскрываем первую неполную группу
        var diagComplete = ChecklistRules.DiagComplete(_config, _states);
        if (diagComplete && !_diagWasComplete) ExpandFirstIncomplete();
        _diagWasComplete = diagComplete;

        var done = _config.AllItems().Count(i => ChecklistRules.StateOf(_states, i.Id) != ItemState.Empty);
        var total = _config.AllItems().Count();
        _progressText.Text = $"Проверено {done} из {total}";
        _progressBar.Value = done;

        RefreshSaveState();
        UpdatePhotoBadge();
    }

    // ---------- Сохранение ----------

    /// <summary>null — поле пустое (допустимо), -1 — введено не число, иначе процент.</summary>
    private int? Battery()
    {
        var text = _batteryBox.Text.Trim();
        if (text.Length == 0) return null;
        return int.TryParse(text, out var value) ? value : -1;
    }

    private void RefreshSaveState()
    {
        var missing = ChecklistRules.MissingItems(_config, _states);
        var battery = Battery();
        string hint;
        if (battery == -1)
            hint = "Ёмкость АКБ — целое число от 1 до 100 (или оставьте поле пустым)";
        else if (missing.Count > 0)
            hint = "Осталось отметить: " + missing.Count + " " + ItemsWord(missing.Count);
        else
            hint = "";
        _saveButton.IsEnabled = hint.Length == 0;
        _saveHint.Text = hint;
    }

    private static string ItemsWord(int n) =>
        n % 10 == 1 && n % 100 != 11 ? "пункт" :
        n % 10 is >= 2 and <= 4 && n % 100 is < 10 or >= 20 ? "пункта" : "пунктов";

    private ChecklistResult BuildResult() => new()
    {
        OrderId = _orderId,
        Phase = ChecklistPhaseNames.Intake,
        SavedAt = DateTimeOffset.Now,
        Master = ChecklistService.MasterName,
        Device = new ChecklistDevice
        {
            Model = _modelBox is not null ? _modelBox.Text.Trim() : _modelFromJob,
            // цвет и память вписывает менеджер в поле «Устройство» заявки — в модель они уже входят
            Imei = _imeiBox is not null ? _imeiBox.Text.Trim() : _imeiFromJob,
            BatteryPercent = Battery() is int b and >= 1 and <= 100 ? b : null,
            LiquidIndicator = _signs, // внешние признаки влаги: "signs" / "noSigns" / ""
            Accessories = _simTray
        },
        Items = ChecklistRules.BuildItems(_config, _states, _comments, _failedParts),
        MasterComment = null,
        MediaCount = new ChecklistMediaCount { Photos = _photos, Videos = _videos }
    };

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

    private void TrySave()
    {
        var battery = Battery();
        if (battery == -1 || !ChecklistRules.CanSaveIntake(_config, _states))
        {
            RefreshSaveState();
            return;
        }
        var result = BuildResult();
        ChecklistService.SaveResult(result);
        ChecklistService.DeleteDraft(_orderId, ChecklistPhaseNames.Intake);
        AppLog.Info("Чеклист приёмки сохранён: " + _orderId);
        _saved(result);
        Close();
    }

    // ---------- Черновик / сохранённый результат ----------

    private void LoadDraftOrResult()
    {
        _loading = true;
        try
        {
            var data = ChecklistService.LoadDraftOrResult(_orderId, ChecklistPhaseNames.Intake);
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
                if (_modelBox is not null && data.Device.Model.Length > 0) _modelBox.Text = data.Device.Model;
                if (_imeiBox is not null) _imeiBox.Text = data.Device.Imei;
                _batteryBox.Text = data.Device.BatteryPercent?.ToString() ?? "";
                _signs = data.Device.LiquidIndicator switch
                {
                    LiquidIndicatorNames.Signs => LiquidIndicatorNames.Signs,
                    LiquidIndicatorNames.NoSigns => LiquidIndicatorNames.NoSigns,
                    // черновики 2.46: «сработали» — это и есть видимые признаки влаги;
                    // «не разбирался»/«не сработали» в признаки не переводим — пусть отметит заново
                    LiquidIndicatorNames.Triggered => LiquidIndicatorNames.Signs,
                    _ => ""
                };
                PaintSigns();
                // совместимость: в старых черновиках тут была свободная «Комплектность» текстом
                _simTray = data.Device.Accessories;
                PaintSim();
            }
            foreach (var row in _rows) row.SyncFromStates(_states, openCommentOnBad: false);
            _diagWasComplete = ChecklistRules.DiagComplete(_config, _states);
        }
        finally
        {
            _loading = false;
        }
    }

    // ---------- Клавиатура (ТЗ раздел 8): 1/2/3 — отметки, Ctrl+Enter — сохранить ----------

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            TrySave();
            e.Handled = true;
            return;
        }
        // в полях ввода цифры — это текст, а не отметки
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
        if (row is null || !row.Triplet.IsEnabled) return;
        row.Triplet.Set(row.Triplet.State == pick.Value ? ItemState.Empty : pick.Value, notify: true);
        e.Handled = true;
    }

    private ItemRow? FocusedRow()
    {
        var focused = Keyboard.FocusedElement as DependencyObject;
        while (focused is not null)
        {
            if (focused is FrameworkElement { Tag: ItemRow row }) return row;
            focused = VisualTreeHelper.GetParent(focused) ?? (focused as FrameworkElement)?.Parent;
        }
        return null;
    }

    // ---------- Строка пункта ----------

    private sealed class ItemRow
    {
        private readonly ChecklistIntakeWindow _window;
        public readonly ChecklistItemConfig Config;
        public readonly StateTriplet Triplet;
        public readonly Border Root;
        private readonly TextBlock _titleText;
        private readonly WrapPanel? _chips;
        private readonly Dictionary<string, Button> _chipButtons = new(StringComparer.Ordinal);
        private readonly TextBox _commentBox;
        private readonly Border _commentHost;
        private bool _commentOpen;

        public bool CommentOpen => _commentOpen;

        public ItemRow(ChecklistIntakeWindow window, ChecklistItemConfig config)
        {
            _window = window;
            Config = config;
            Triplet = new StateTriplet { NaAllowed = config.AllowNa };
            Triplet.Changed += state => window.OnRowStateChanged(this, state);

            Root = new Border
            {
                Padding = new Thickness(0, 8, 0, 8),
                BorderBrush = ChecklistUi.LineBrush,
                BorderThickness = new Thickness(0, 0, 0, 1),
                Tag = this // для клавиш 1/2/3: окно ищет строку, в которой фокус
            };
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Root.Child = grid;

            var texts = new StackPanel();
            var titleLine = new StackPanel { Orientation = Orientation.Horizontal };
            _titleText = new TextBlock
            {
                Text = config.Title,
                FontSize = 13.5,
                Foreground = ChecklistUi.TextBrush,
                VerticalAlignment = VerticalAlignment.Center
            };
            titleLine.Children.Add(_titleText);
            // значок «i» с подсказкой (у камер и микрофонов, ТЗ раздел 4)
            if (config.Info.Length > 0)
            {
                titleLine.Children.Add(new Border
                {
                    Width = 17,
                    Height = 17,
                    CornerRadius = new CornerRadius(9),
                    BorderBrush = ChecklistUi.MutedBrush,
                    BorderThickness = new Thickness(1),
                    Margin = new Thickness(7, 0, 0, 0),
                    ToolTip = config.Info,
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = new TextBlock
                    {
                        Text = "i",
                        FontSize = 11,
                        FontStyle = FontStyles.Italic,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = ChecklistUi.MutedBrush,
                        HorizontalAlignment = HorizontalAlignment.Center
                    }
                });
            }
            texts.Children.Add(titleLine);
            if (config.Hint.Length > 0)
                texts.Children.Add(new TextBlock
                {
                    Text = config.Hint,
                    FontSize = 11.5,
                    Foreground = ChecklistUi.MutedBrush,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 2, 0, 0)
                });

            // чипы частей у составных пунктов — видны при ✕ (ТЗ раздел 4)
            if (config.HasParts)
            {
                _chips = new WrapPanel { Margin = new Thickness(0, 6, 0, 0), Visibility = Visibility.Collapsed };
                foreach (var part in config.Parts!)
                {
                    var chip = new Button
                    {
                        Content = part,
                        MinHeight = 26,
                        Padding = new Thickness(10, 1, 10, 1),
                        FontSize = 12,
                        Margin = new Thickness(0, 0, 6, 6)
                    };
                    var partName = part;
                    chip.Click += (_, _) => window.TogglePart(this, partName);
                    _chipButtons[part] = chip;
                    _chips.Children.Add(chip);
                }
                texts.Children.Add(_chips);
            }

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
                Margin = new Thickness(0, 6, 0, 0),
                Child = ChecklistUi.WithPlaceholder(_commentBox,
                    config.CommentHint.Length > 0 ? config.CommentHint : "Комментарий (не обязательно)…")
            };
            texts.Children.Add(_commentHost);
            grid.Children.Add(texts);

            var controls = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(12, 0, 0, 0)
            };
            var commentButton = new Button
            {
                Content = ChecklistUi.Icon(ChecklistUi.IconComment, 15),
                MinWidth = 32,
                MinHeight = 32,
                Padding = new Thickness(4),
                Background = Brushes.Transparent,
                ToolTip = "Комментарий к пункту"
            };
            commentButton.Click += (_, _) => window.ToggleComment(this);
            controls.Children.Add(commentButton);
            controls.Children.Add(new Border { Margin = new Thickness(8, 0, 0, 0), Child = Triplet.Element });
            Grid.SetColumn(controls, 1);
            grid.Children.Add(controls);
        }

        public void SetEnabled(bool enabled)
        {
            Triplet.SetEnabled(enabled);
            _titleText.Opacity = enabled ? 1.0 : 0.45;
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
                // Прокрутить к раскрывшемуся полю после перекомпоновки (2.48): поле не должно
                // открываться за краем экрана — мастеру сразу видно, куда писать
                _commentHost.Dispatcher.BeginInvoke(DispatcherPriority.Loaded,
                    () => _commentHost.BringIntoView());
            }
        }

        /// <summary>Подтянуть состояние из словаря (после «Всё исправно», «Устройство не включается»,
        /// загрузки черновика). Комментарий раскрывается, если он не пустой.</summary>
        public void SyncFromStates(IReadOnlyDictionary<string, ItemState> states, bool openCommentOnBad)
        {
            var state = ChecklistRules.StateOf(states, Config.Id);
            Triplet.Set(state, notify: false);
            ShowChips(state == ItemState.Bad && Config.HasParts);
            if (_window._failedParts.TryGetValue(Config.Id, out var selected)) PaintChips(selected);
            // текст комментария — из черновика/результата в поле (TextChanged сам обновит словарь)
            var comment = _window._comments.TryGetValue(Config.Id, out var saved) ? saved : "";
            if (_commentBox.Text != comment) _commentBox.Text = comment;
            if (openCommentOnBad && state == ItemState.Bad) ShowComment(true);
            else if (comment.Length > 0) ShowComment(true, focus: false);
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

    // ---------- Секция группы ----------

    private sealed class GroupSection
    {
        public readonly ChecklistGroupConfig Config;
        public readonly Border Card;
        private readonly StackPanel _items;
        private readonly TextBlock _arrow;
        private readonly TextBlock _titleText;
        private readonly TextBlock _counter;
        private readonly Button? _allOk;

        public bool Expanded { get; private set; }

        public GroupSection(ChecklistIntakeWindow window, ChecklistGroupConfig config)
        {
            Config = config;
            Card = new Border
            {
                Background = ChecklistUi.CardBg,
                BorderBrush = ChecklistUi.CardEdge,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Margin = new Thickness(0, 0, 0, 10),
                SnapsToDevicePixels = true
            };
            var stack = new StackPanel();
            Card.Child = stack;

            var header = new Border
            {
                Padding = new Thickness(14, 10, 14, 10),
                Cursor = Cursors.Hand,
                Background = Brushes.Transparent
            };
            var headGrid = new Grid();
            headGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // стрелка
            headGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // название
            headGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // бейдж
            headGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            headGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // счётчик
            headGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // «Всё исправно»
            _arrow = new TextBlock
            {
                Text = "▸",
                FontSize = 13,
                Foreground = ChecklistUi.MutedBrush,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0)
            };
            headGrid.Children.Add(_arrow);
            _titleText = new TextBlock
            {
                Text = config.Title,
                FontSize = 15,
                FontWeight = FontWeights.SemiBold,
                Foreground = ChecklistUi.TextBrush,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(_titleText, 1);
            headGrid.Children.Add(_titleText);
            if (config.Mandatory)
            {
                var badge = new Border
                {
                    Background = ChecklistUi.BadgeBrush,
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(8, 2, 8, 2),
                    Margin = new Thickness(8, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = new TextBlock
                    {
                        Text = "обязательно, по порядку",
                        FontSize = 11,
                        Foreground = Brushes.White
                    }
                };
                Grid.SetColumn(badge, 2);
                headGrid.Children.Add(badge);
            }
            _counter = new TextBlock
            {
                FontSize = 12,
                Foreground = ChecklistUi.MutedBrush,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(_counter, 4);
            headGrid.Children.Add(_counter);
            // «Всё исправно» — только у необязательных групп (ТЗ раздел 6)
            if (!config.Mandatory && config.BulkOk)
            {
                _allOk = new Button
                {
                    Content = "Всё исправно",
                    MinHeight = 28,
                    Padding = new Thickness(8, 1, 8, 1),
                    FontSize = 12,
                    Background = Brushes.Transparent,
                    Foreground = ChecklistUi.AccentBrush,
                    Margin = new Thickness(10, 0, 0, 0),
                    ToolTip = "Отметить «✓ Исправно» все непомеченные пункты группы"
                };
                _allOk.Click += (_, _) => window.ApplyAllOk(this);
                Grid.SetColumn(_allOk, 5);
                headGrid.Children.Add(_allOk);
            }
            header.Child = headGrid;
            header.MouseLeftButtonDown += (_, _) => window.ToggleSection(this);
            stack.Children.Add(header);

            _items = new StackPanel { Margin = new Thickness(14, 0, 14, 6), Visibility = Visibility.Collapsed };
            foreach (var item in config.Items)
            {
                var row = new ItemRow(window, item);
                window._rows.Add(row);
                _items.Children.Add(row.Root);
            }
            stack.Children.Add(_items);
        }

        public void SetExpanded(bool expanded)
        {
            Expanded = expanded;
            _items.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
            _arrow.Text = expanded ? "▾" : "▸";
        }

        /// <summary>Счётчик «N из M», доступность «Всё исправно», приглушение недоступной группы.</summary>
        public void Refresh(ChecklistConfig config, IReadOnlyDictionary<string, ItemState> states)
        {
            var enabled = ChecklistRules.IsGroupEnabled(config, states, Config);
            var done = Config.Items.Count(i => ChecklistRules.StateOf(states, i.Id) != ItemState.Empty);
            _counter.Text = $"{done} из {Config.Items.Count}";
            _titleText.Opacity = enabled ? 1.0 : 0.45;
            _counter.Opacity = enabled ? 1.0 : 0.45;
            if (_allOk is not null)
            {
                _allOk.IsEnabled = enabled && done < Config.Items.Count;
                _allOk.ToolTip = enabled
                    ? "Отметить «✓ Исправно» все непомеченные пункты группы"
                    : "Сначала заполните «Диагностику устройства»";
            }
        }
    }
}
