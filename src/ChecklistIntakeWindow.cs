using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ServisLegko.Core;
using ServisLegko.Core.Checklist;

namespace RepairAlert;

/// <summary>
/// Окно «Приёмка устройства» (модуль «Чеклист iPhone», 2.48): 18 пунктов в 7 этапах,
/// по одному этапу за раз. Пошаговый интерфейс по ТЗ на обновление чеклиста v2.47:
/// индикатор прогресса из 7 сегментов, активный пункт, клавиатура (1/2/3 — отметки,
/// C — комментарий, Enter — далее, Backspace — назад, Esc — отменить автопереход,
/// Ctrl+Enter — сохранить), автоматический переход через 2 секунды после заполнения
/// этапа БЕЗ дефектов; этап с дефектом ждёт комментарий бессрочно — Enter в поле
/// комментария переносит к следующему пункту/этапу (2.48). Бизнес-логика (порядок диагностики, «Всё исправно», «Устройство не включается»,
/// черновик, фото/видео, сохранение) — без изменений, правила — в ServisLegko.Core.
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
    private bool _loading;
    // Черновик на диск — с задержкой 400 мс (2.48): не писать файл на каждый символ
    private readonly DispatcherTimer _draftDebounce = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private bool _draftDirty;

    // Пошаговый интерфейс (ТЗ на обновление чеклиста v2.47)
    private int _step;                 // текущий этап, 0..Groups.Count-1
    private int _activeIndex;          // активный пункт текущего этапа
    private DispatcherTimer? _autoTimer;  // ожидающий автоматический переход (2 секунды)
    private bool _autoCancelled;       // пользователь отменил автопереход клавишей Esc

    private readonly List<Border> _stepDots = new();
    private TextBlock _stepTitle = null!;
    private TextBlock _overallText = null!;
    private TextBlock _kicker = null!;
    private TextBlock _heading = null!;
    private TextBlock _stageCounter = null!;
    private Button _allOkButton = null!;
    private Border _diagNote = null!;
    private StackPanel _rowsPanel = null!;
    private Button _backButton = null!;
    private Button _nextButton = null!;
    private TextBlock _statusText = null!;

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

    private ChecklistGroupConfig CurrentGroup => _config.Groups[_step];
    private int LastStep => _config.Groups.Count - 1;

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

        // Компактное окно по мобильному прототипу (2.48): узкая колонка, а не весь экран
        Ui.Prepare(this, "Приёмка устройства · Заявка " + orderId, 660, 820, 600, 640);
        ResizeMode = ResizeMode.CanResize;
        // Окна чеклиста всегда светлые (ТЗ раздел 8) — независимо от темы программы
        Background = ChecklistUi.Bg;
        Foreground = ChecklistUi.TextBrush;

        // Узкая колонка по мобильному прототипу (2.48): не растягиваемся на весь экран
        var root = new Grid
        {
            Margin = new Thickness(10, 14, 10, 12),
            MaxWidth = 560,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // заголовок + «…»
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // шапка устройства
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // индикатор этапов
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // пункты этапа
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // предупреждение о фото
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // подвал
        Content = root;

        BuildTitleRow(root);
        BuildDeviceCard(root);
        BuildStepper(root);
        BuildStagePanel(root);
        BuildFooter(root);

        LoadDraftOrResult();
        // Начинаем с первого незаполненного этапа (порядок этапов совпадает с порядком
        // групп конфига; если всё заполнено — с диагностики, дальше можно листать)
        EnterStage(FirstIncompleteStep());

        _draftDebounce.Tick += (_, _) => { _draftDebounce.Stop(); SaveDraftNow(); };
        // Закрытие окна: недописанный по таймеру черновик сохраняем сразу, чтобы не потерять
        Closed += (_, _) => { _draftDebounce.Stop(); SaveDraftNow(); };
    }

    // ---------- Заголовок и меню «…» ----------

    private void BuildTitleRow(Grid root)
    {
        // Шапка по мобильному прототипу (2.48): тёмная карточка — сервис, заголовок,
        // короткий номер заявки и версия. Справка по клавишам живёт внизу карточки этапа
        var header = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(0x17, 0x25, 0x36)),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(16, 12, 16, 12),
            SnapsToDevicePixels = true
        };
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Child = grid;

        Brush OnDark(byte alpha) => new SolidColorBrush(Color.FromArgb(alpha, 255, 255, 255));
        var stack = new StackPanel();
        stack.Children.Add(new TextBlock
        {
            Text = "СЕРВИС ЛЕГКО · ЧЕКЛИСТ",
            FontSize = 10,
            FontWeight = FontWeights.Bold,
            Foreground = OnDark(184)
        });
        stack.Children.Add(new TextBlock
        {
            Text = "Приёмка устройства",
            FontSize = 18,
            FontWeight = FontWeights.SemiBold,
            Foreground = Brushes.White,
            Margin = new Thickness(0, 4, 0, 2)
        });
        // Полный id заявки — длинный GUID, в шапке показываем короткий
        var shortId = _orderId.Length > 8 ? _orderId[..8] : _orderId;
        stack.Children.Add(new TextBlock
        {
            Text = "Заявка № " + shortId + (_modelFromJob.Length > 0 ? " · " + _modelFromJob : ""),
            FontSize = 12,
            Foreground = OnDark(204)
        });
        grid.Children.Add(stack);

        var right = new StackPanel { Orientation = Orientation.Horizontal };
        right.Children.Add(new TextBlock
        {
            Text = "v" + SecurityService.AppVersion,
            FontSize = 11,
            Foreground = OnDark(204),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0)
        });
        var more = new Button
        {
            Content = new TextBlock { Text = "…", FontSize = 18, FontWeight = FontWeights.Bold },
            MinWidth = 40,
            MinHeight = 32,
            Padding = new Thickness(8, 0, 8, 0),
            Background = OnDark(30),
            Foreground = Brushes.White,
            ToolTip = "Дополнительные действия",
            VerticalAlignment = VerticalAlignment.Center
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
        right.Children.Add(more);
        Grid.SetColumn(right, 1);
        grid.Children.Add(right);
        root.Children.Add(header);
    }

    // ---------- Шапка устройства (ТЗ раздел 5) ----------

    private void BuildDeviceCard(Grid root)
    {
        // Компактная сетка 2×2 по мобильному прототипу (2.48): модель + код разблокировки,
        // АКБ + SIM-лоток; IMEI — мелкой строкой, графический ключ — во всю ширину
        var card = new Border
        {
            Background = ChecklistUi.CardBg,
            BorderBrush = ChecklistUi.CardEdge,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(14, 8, 14, 10),
            Margin = new Thickness(0, 10, 0, 8),
            SnapsToDevicePixels = true
        };
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // модель + пароль
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // АКБ + SIM
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // IMEI
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // графический ключ
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        card.Child = grid;

        // Модель: из заявки текстом (цвет и память пишет менеджер в поле «Устройство»
        // заявки — мастер их не вводит); если пусто — ввод вручную (ТЗ раздел 5)
        if (_modelFromJob.Length > 0)
        {
            var modelPanel = new StackPanel { Margin = new Thickness(0, 4, 10, 2) };
            modelPanel.Children.Add(ChecklistUi.MutedText("Модель устройства", 11));
            modelPanel.Children.Add(new TextBlock
            {
                Text = _modelFromJob,
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
                Foreground = ChecklistUi.TextBrush,
                TextWrapping = TextWrapping.Wrap
            });
            grid.Children.Add(modelPanel);
        }
        else
        {
            _modelBox = ChecklistUi.Field();
            _modelBox.TextChanged += (_, _) => SaveDraft();
            grid.Children.Add(Labeled("Модель", ChecklistUi.WithPlaceholder(_modelBox, "например, iPhone 14 Pro")));
        }

        // Код разблокировки — крупно (прототип раздел 9); графический ключ — отдельной строкой
        var isPattern = PatternLockCode.TryParse(_passwordFromJob, out _);
        if (_passwordFromJob.Length > 0 && !isPattern)
        {
            var passPanel = new StackPanel { Margin = new Thickness(0, 4, 0, 2) };
            passPanel.Children.Add(ChecklistUi.MutedText("Код разблокировки", 11));
            passPanel.Children.Add(new TextBlock
            {
                Text = _passwordFromJob,
                FontSize = 20,
                FontWeight = FontWeights.Bold,
                Foreground = ChecklistUi.TextBrush
            });
            Grid.SetColumn(passPanel, 1);
            grid.Children.Add(passPanel);
        }

        _batteryBox = ChecklistUi.Field();
        _batteryBox.MaxLength = 3;
        _batteryBox.ToolTip = "Целое число от 1 до 100. Пусто — если измерить нельзя.";
        _batteryBox.TextChanged += (_, _) =>
        {
            UpdateStageUi();
            SaveDraft();
        };
        var batteryPanel = Labeled("Уровень АКБ, %", _batteryBox);
        Grid.SetRow(batteryPanel, 1);
        grid.Children.Add(batteryPanel);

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
        Grid.SetRow(simPanel, 1);
        Grid.SetColumn(simPanel, 1);
        grid.Children.Add(simPanel);

        // IMEI: из заявки — мелкой строкой; иначе поле во всю ширину
        if (_imeiFromJob.Length > 0)
        {
            var imei = ChecklistUi.MutedText("IMEI / серийный номер: " + _imeiFromJob, 11);
            imei.Margin = new Thickness(0, 4, 0, 0);
            Grid.SetRow(imei, 2);
            Grid.SetColumnSpan(imei, 2);
            grid.Children.Add(imei);
        }
        else
        {
            _imeiBox = ChecklistUi.Field();
            _imeiBox.TextChanged += (_, _) => SaveDraft();
            var p = Labeled("IMEI / серийный номер", _imeiBox);
            Grid.SetRow(p, 2);
            Grid.SetColumnSpan(p, 2);
            grid.Children.Add(p);
        }

        if (isPattern)
        {
            var patternBlock = BuildPasswordBlock();
            Grid.SetRow(patternBlock, 3);
            Grid.SetColumnSpan(patternBlock, 2);
            grid.Children.Add(patternBlock);
        }

        // Внешние признаки влаги — компактная строка под карточкой (прототип раздел 8)
        var moisture = new Border
        {
            Background = ChecklistUi.CardBg,
            BorderBrush = ChecklistUi.CardEdge,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(14, 6, 14, 6),
            Margin = new Thickness(0, 0, 0, 10),
            SnapsToDevicePixels = true
        };
        var moistureGrid = new Grid();
        moistureGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        moistureGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        moistureGrid.Children.Add(new TextBlock
        {
            Text = "Внешние признаки попадания влаги",
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = ChecklistUi.TextBrush,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap
        });
        var signsButtons = new StackPanel { Orientation = Orientation.Horizontal };
        _signsYes = SignsButton("Есть", LiquidIndicatorNames.Signs);
        _signsNo = SignsButton("Нет", LiquidIndicatorNames.NoSigns);
        signsButtons.Children.Add(_signsYes);
        signsButtons.Children.Add(_signsNo);
        Grid.SetColumn(signsButtons, 1);
        moistureGrid.Children.Add(signsButtons);
        moisture.Child = moistureGrid;

        var stack = new StackPanel();
        stack.Children.Add(card);
        stack.Children.Add(moisture);
        Grid.SetRow(stack, 1);
        root.Children.Add(stack);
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

    // ---------- Индикатор этапов (ТЗ на обновление чеклиста, раздел 3) ----------

    private void BuildStepper(Grid root)
    {
        // Индикатор этапов — белая карточка, как в прототипе (2.48)
        var card = new Border
        {
            Background = ChecklistUi.CardBg,
            BorderBrush = ChecklistUi.CardEdge,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(14, 10, 14, 10),
            Margin = new Thickness(0, 0, 0, 10),
            SnapsToDevicePixels = true
        };
        var wrap = new StackPanel();
        card.Child = wrap;
        var uniform = new UniformGrid { Rows = 1, Height = 5, Margin = new Thickness(0, 2, 0, 6) };
        foreach (var _ in _config.Groups)
        {
            var dot = new Border
            {
                CornerRadius = new CornerRadius(3),
                Background = ChecklistUi.FieldBg,
                Margin = new Thickness(0, 0, 5, 0)
            };
            // равные сегменты во всю ширину даёт UniformGrid
            _stepDots.Add(dot);
            uniform.Children.Add(dot);
        }
        wrap.Children.Add(uniform);

        var meta = new Grid();
        meta.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        meta.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _stepTitle = new TextBlock
        {
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = ChecklistUi.TextBrush
        };
        meta.Children.Add(_stepTitle);
        _overallText = new TextBlock
        {
            FontSize = 11,
            Foreground = ChecklistUi.MutedBrush,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        Grid.SetColumn(_overallText, 1);
        meta.Children.Add(_overallText);
        wrap.Children.Add(meta);

        Grid.SetRow(card, 2);
        root.Children.Add(card);
    }

    // ---------- Панель этапа: заголовок, пункты, подсказка по клавишам ----------

    private void BuildStagePanel(Grid root)
    {
        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var stack = new StackPanel();
        scroll.Content = stack;
        Grid.SetRow(scroll, 3);
        root.Children.Add(scroll);

        var card = new Border
        {
            Background = ChecklistUi.CardBg,
            BorderBrush = ChecklistUi.CardEdge,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            SnapsToDevicePixels = true
        };
        var cardStack = new StackPanel();
        card.Child = cardStack;
        stack.Children.Add(card);

        // Заголовок этапа: «ЭТАП 01», название группы, счётчик, «Всё исправно»
        var head = new Grid { Margin = new Thickness(18, 14, 18, 8) };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var headTexts = new StackPanel();
        _kicker = new TextBlock
        {
            FontSize = 10,
            FontWeight = FontWeights.Bold,
            Foreground = ChecklistUi.AccentBrush
        };
        headTexts.Children.Add(_kicker);
        _heading = new TextBlock
        {
            FontSize = 19,
            FontWeight = FontWeights.SemiBold,
            Foreground = ChecklistUi.TextBrush,
            Margin = new Thickness(0, 2, 0, 0)
        };
        headTexts.Children.Add(_heading);
        head.Children.Add(headTexts);

        var headRight = new StackPanel { Orientation = Orientation.Horizontal };
        _stageCounter = new TextBlock
        {
            FontSize = 12,
            Foreground = ChecklistUi.MutedBrush,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 10, 0)
        };
        headRight.Children.Add(_stageCounter);
        _allOkButton = new Button
        {
            Content = "Всё исправно в этом блоке",
            MinHeight = 28,
            Padding = new Thickness(10, 1, 10, 1),
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Background = ChecklistUi.FieldBg,
            Foreground = ChecklistUi.AccentBrush,
            ToolTip = "Отметить «✓ Исправно» все непомеченные пункты блока"
        };
        _allOkButton.Click += (_, _) => ApplyAllOk();
        headRight.Children.Add(_allOkButton);
        Grid.SetColumn(headRight, 1);
        head.Children.Add(headRight);
        cardStack.Children.Add(head);

        _rowsPanel = new StackPanel { Margin = new Thickness(18, 0, 18, 4) };
        cardStack.Children.Add(_rowsPanel);

        // Справка по клавишам — всегда видна внизу панели (без всплывающих подсказок,
        // как и раньше: про горячие клавиши написано в интерфейсе, не во всплывашках)
        var keyHelp = new Border
        {
            Background = ChecklistUi.FieldBg,
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 8, 12, 8),
            Margin = new Thickness(18, 6, 18, 8)
        };
        keyHelp.Child = new TextBlock
        {
            Text = "Клавиатура:  1 — исправно · 2 — дефект · 3 — не проверено · " +
                   "C — комментарий пункта · Enter — далее · Backspace — назад · Esc — отменить автопереход",
            FontSize = 11,
            Foreground = ChecklistUi.MutedBrush,
            TextWrapping = TextWrapping.Wrap
        };
        cardStack.Children.Add(keyHelp);

        // Пояснение у диагностики: без неё остальные этапы недоступны (ТЗ раздел 3)
        _diagNote = new Border
        {
            Background = ChecklistUi.FieldBg,
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 8, 12, 8),
            Margin = new Thickness(0, 8, 0, 0),
            Child = new TextBlock
            {
                Text = "Сначала заверши диагностику — после этого откроется следующий блок.",
                FontSize = 11,
                Foreground = ChecklistUi.MutedBrush
            }
        };
        stack.Children.Add(_diagNote);
    }

    // ---------- Переходы между этапами ----------

    private int FirstIncompleteStep()
    {
        for (var i = 0; i < _config.Groups.Count; i++)
            if (_config.Groups[i].Items.Any(item => ChecklistRules.StateOf(_states, item.Id) == ItemState.Empty))
                return i;
        return 0;
    }

    private void EnterStage(int step)
    {
        StopAutoTimer();
        _autoCancelled = false;
        _step = Math.Clamp(step, 0, LastStep);
        RebuildRows();
        // активный пункт — первый неотмеченный, иначе последний (ТЗ раздел 4:
        // предсказуемое перемещение активной строки)
        var firstEmpty = CurrentGroup.Items.FindIndex(item => ChecklistRules.StateOf(_states, item.Id) == ItemState.Empty);
        _activeIndex = firstEmpty >= 0 ? firstEmpty : CurrentGroup.Items.Count - 1;
        UpdateStageUi();
        // Фокус на триплет активного пункта — клавиши 1/2/3 работают без мыши
        _rowsPanel.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (_activeIndex >= 0 && _activeIndex < _rows.Count) _rows[_activeIndex].Triplet.FocusOk();
        });
    }

    private void RebuildRows()
    {
        _rows.Clear();
        _rowsPanel.Children.Clear();
        foreach (var item in CurrentGroup.Items)
        {
            var row = new ItemRow(this, item);
            _rows.Add(row);
            _rowsPanel.Children.Add(row.Root);
        }
        foreach (var row in _rows) row.SyncFromStates(_states, openCommentOnBad: false);
        PaintActive();
    }

    private void GoNext()
    {
        if (!StageComplete()) return;
        if (_step == LastStep)
        {
            TrySave();
            return;
        }
        EnterStage(_step + 1);
    }

    private void GoBack()
    {
        if (_step == 0) return;
        EnterStage(_step - 1); // «Назад» не теряет введённые значения (ТЗ раздел 3)
    }

    private bool StageComplete() =>
        CurrentGroup.Items.All(item => ChecklistRules.StateOf(_states, item.Id) != ItemState.Empty);

    /// <summary>Обновить индикатор этапов, заголовок, счётчики и состояние кнопок
    /// после любого изменения отметок или перехода.</summary>
    private void UpdateStageUi()
    {
        var group = CurrentGroup;
        var doneInGroup = group.Items.Count(item => ChecklistRules.StateOf(_states, item.Id) != ItemState.Empty);
        var totalDone = _config.AllItems().Count(item => ChecklistRules.StateOf(_states, item.Id) != ItemState.Empty);
        var total = _config.AllItems().Count();

        for (var i = 0; i < _stepDots.Count; i++)
        {
            var stageDone = _config.Groups[i].Items.All(item => ChecklistRules.StateOf(_states, item.Id) != ItemState.Empty);
            _stepDots[i].Background = i == _step
                ? ChecklistUi.AccentBrush
                : stageDone ? ChecklistUi.OkBrush : ChecklistUi.FieldBg;
        }
        _stepTitle.Text = $"Этап {_step + 1} из {_config.Groups.Count}";
        _overallText.Text = $"{totalDone} из {total} проверок";
        _kicker.Text = "ЭТАП " + (_step + 1).ToString("00");
        _heading.Text = group.Title;
        _stageCounter.Text = $"{doneInGroup} / {group.Items.Count}";
        // «Всё исправно» — только для групп, где разрешено (на диагностику не действует)
        var bulkAllowed = !group.Mandatory && group.BulkOk && ChecklistRules.IsGroupEnabled(_config, _states, group);
        _allOkButton.Visibility = bulkAllowed ? Visibility.Visible : Visibility.Collapsed;
        _allOkButton.IsEnabled = doneInGroup < group.Items.Count;
        _diagNote.Visibility = _step == 0 ? Visibility.Visible : Visibility.Collapsed;

        PaintRowAvailability();
        PaintActive();
        UpdateNav();
        UpdatePhotoBadge();
    }

    /// <summary>Доступность пунктов текущего этапа: диагностика — строго по порядку,
    /// остальные группы доступны, только когда диагностика заполнена (правила — в Core).</summary>
    private void PaintRowAvailability()
    {
        foreach (var row in _rows)
            row.SetEnabled(ChecklistRules.IsItemEnabled(_config, _states, row.Config));
    }

    private void PaintActive()
    {
        for (var i = 0; i < _rows.Count; i++)
            _rows[i].SetActive(i == _activeIndex);
    }

    private void SetActiveRow(int index)
    {
        if (index < 0 || index >= _rows.Count) return;
        _activeIndex = index;
        PaintActive();
    }

    // ---------- Подвал: фото (QR), «Заполнить позже», навигация, сохранение ----------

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

        // Подвал в два ряда (2.48, узкая колонка): сверху фото/позже/статус, снизу навигация
        var footer = new Grid { Margin = new Thickness(0, 4, 0, 0) };
        footer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        footer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var topRow = new Grid();
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // QR
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // заполнить позже
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); // статус

        var photo = new Button
        {
            MinHeight = 40,
            Padding = new Thickness(12, 4, 12, 4),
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
        topRow.Children.Add(photo);

        var later = new Button
        {
            Content = "Заполнить позже",
            MinHeight = 40,
            Padding = new Thickness(10, 4, 10, 4),
            FontSize = 13,
            Background = Brushes.Transparent,
            Foreground = ChecklistUi.MutedBrush,
            Margin = new Thickness(2, 0, 0, 0),
            ToolTip = "Черновик сохранится. В карточке заявки останется метка «Чеклист приёмки не заполнен»."
        };
        later.Click += (_, _) => Close();
        Grid.SetColumn(later, 1);
        topRow.Children.Add(later);

        _statusText = new TextBlock
        {
            FontSize = 12,
            Foreground = ChecklistUi.MutedBrush,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(8, 0, 2, 0)
        };
        Grid.SetColumn(_statusText, 2);
        topRow.Children.Add(_statusText);
        footer.Children.Add(topRow);

        var navRow = new Grid { Margin = new Thickness(0, 8, 0, 0) };
        navRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        navRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // назад
        navRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // далее / сохранить

        _backButton = new Button
        {
            Content = "← Назад",
            MinHeight = 42,
            Padding = new Thickness(14, 4, 14, 4),
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Background = ChecklistUi.CardBg,
            Foreground = ChecklistUi.TextBrush,
            BorderBrush = ChecklistUi.CardEdge,
            BorderThickness = new Thickness(1),
            ToolTip = "Вернуться на предыдущий этап (Backspace) — отметки не теряются"
        };
        _backButton.Click += (_, _) => GoBack();
        Grid.SetColumn(_backButton, 1);
        navRow.Children.Add(_backButton);

        _nextButton = new Button
        {
            MinHeight = 42,
            Padding = new Thickness(18, 4, 18, 4),
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Background = ChecklistUi.AccentBrush,
            Foreground = Brushes.White,
            Margin = new Thickness(6, 0, 0, 0)
        };
        _nextButton.Click += (_, _) => GoNext();
        Grid.SetColumn(_nextButton, 2);
        navRow.Children.Add(_nextButton);

        Grid.SetRow(navRow, 1);
        footer.Children.Add(navRow);

        Grid.SetRow(footer, 5);
        root.Children.Add(footer);
    }

    /// <summary>Состояние кнопок навигации и текст статуса в подвале.
    /// Действие завершения на последнем этапе — «Сохранить и начать ремонт»
    /// (автоперехода за пределы последнего этапа нет, ТЗ раздел 5).</summary>
    private void UpdateNav()
    {
        var complete = StageComplete();
        _backButton.IsEnabled = _step > 0;
        var last = _step == LastStep;
        _nextButton.Content = last ? "Сохранить и начать ремонт" : "Далее →";
        _nextButton.IsEnabled = last ? SaveReady() : complete;
        _nextButton.ToolTip = last
            ? "Активна, когда отмечены все 18 пунктов (Ctrl+Enter)"
            : "Перейти к следующему этапу (Enter) — активна, когда все пункты этапа отмечены";

        if (_autoTimer is not null)
        {
            _statusText.Text = "Этап заполнен. Переход дальше через 2 секунды — Esc отмена";
            return;
        }
        // Этап заполнен, но есть дефект (2.48): ждём комментарий, автоперехода нет
        if (complete && _step < LastStep &&
            CurrentGroup.Items.Any(item => ChecklistRules.StateOf(_states, item.Id) == ItemState.Bad))
        {
            _statusText.Text = "Дефект отмечен — допишите комментарий и нажмите Enter в его поле, либо «Далее →»";
            return;
        }
        var missing = ChecklistRules.MissingItems(_config, _states).Count;
        var battery = Battery();
        if (battery == -1)
            _statusText.Text = "Ёмкость АКБ — целое число от 1 до 100 (или оставьте поле пустым)";
        else if (missing > 0)
            _statusText.Text = last
                ? "Осталось отметить: " + missing + " " + ItemsWord(missing)
                : "Осталось отметить: " +
                  CurrentGroup.Items.Count(item => ChecklistRules.StateOf(_states, item.Id) == ItemState.Empty) +
                  " " + ItemsWord(CurrentGroup.Items.Count(item => ChecklistRules.StateOf(_states, item.Id) == ItemState.Empty)) +
                  " в этом блоке";
        else if (last)
            _statusText.Text = "Все этапы пройдены — можно сохранять";
        else
            _statusText.Text = "Можно переходить к следующему этапу";
    }

    private bool SaveReady()
    {
        var missing = ChecklistRules.MissingItems(_config, _states).Count;
        return missing == 0 && Battery() != -1;
    }

    // ---------- Умный переход между этапами (ТЗ раздел 5) ----------

    /// <summary>После заполнения всех пунктов этапа — таймер на 2 секунды, затем
    /// автоматический переход. Esc отменяет только ожидающий переход; если этап снова
    /// стал незаполненным — таймер останавливается. Одновременно таймеров не бывает.
    /// Этап с отмеченным дефектом (2.48) дальше сам не переходит: ждём комментарий
    /// бессрочно, Enter в поле комментария переносит к следующему пункту/этапу.</summary>
    private void ScheduleAuto()
    {
        StopAutoTimer();
        var complete = StageComplete();
        if (!complete) _autoCancelled = false;
        var hasBad = complete &&
            CurrentGroup.Items.Any(item => ChecklistRules.StateOf(_states, item.Id) == ItemState.Bad);
        if (complete && !hasBad && !_autoCancelled && _step < LastStep)
        {
            _autoTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            _autoTimer.Tick += (_, _) =>
            {
                StopAutoTimer();
                EnterStage(_step + 1);
            };
            _autoTimer.Start();
        }
        UpdateNav();
    }

    private void StopAutoTimer()
    {
        if (_autoTimer is null) return;
        _autoTimer.Stop();
        _autoTimer = null;
    }

    private void CancelAutoByEsc()
    {
        if (_autoTimer is null) return;
        StopAutoTimer();
        _autoCancelled = true;
        _statusText.Text = "Автопереход отменён. Остаёмся на этом этапе — нажми «Далее», когда будешь готов.";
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
        SaveDraft();
        UpdateStageUi();
        ScheduleAuto();
        // ✓/—: активная строка перемещается к следующему незаполненному пункту этапа;
        // если таких нет — активной остаётся последняя строка до перехода (ТЗ раздел 4).
        // При ✕ фокус остаётся в только что открывшемся комментарии.
        if (state is ItemState.Ok or ItemState.Na)
        {
            var index = _rows.IndexOf(row);
            var next = _rows.FindIndex(r => ChecklistRules.StateOf(_states, r.Config.Id) == ItemState.Empty);
            _activeIndex = next >= 0 ? next : (index >= 0 ? index : _activeIndex);
            PaintActive();
            if (_activeIndex >= 0 && _activeIndex < _rows.Count) _rows[_activeIndex].Triplet.FocusOk();
        }
    }

    private void OnCommentChanged(string itemId, string text)
    {
        if (text.Trim().Length > 0) _comments[itemId] = text;
        else _comments.Remove(itemId);
        SaveDraft();
    }

    /// <summary>Enter в поле комментария (2.48): комментарий готов — переходим к следующему
    /// незаполненному пункту этапа; если этап заполнен — к следующему этапу
    /// (на последнем этапе это «Сохранить и начать ремонт»).</summary>
    private void OnCommentConfirmed(ItemRow row)
    {
        StopAutoTimer();
        if (StageComplete())
        {
            GoNext();
            return;
        }
        var next = _rows.FindIndex(r => ChecklistRules.StateOf(_states, r.Config.Id) == ItemState.Empty);
        if (next >= 0)
        {
            SetActiveRow(next);
            _rows[next].Triplet.FocusOk();
        }
        else
        {
            row.Triplet.FocusOk();
        }
    }

    private void ToggleComment(ItemRow row)
    {
        row.ShowComment(!row.CommentOpen);
        if (row.CommentOpen)
        {
            var index = _rows.IndexOf(row);
            if (index >= 0) SetActiveRow(index);
        }
    }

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

    private void ApplyAllOk()
    {
        if (!ChecklistRules.ApplyAllOk(CurrentGroup, _states)) return;
        foreach (var row in _rows) row.SyncFromStates(_states, openCommentOnBad: false);
        SaveDraft();
        UpdateStageUi();
        ScheduleAuto();
        // активный пункт — первый незаполненный (их нет — последний)
        var firstEmpty = _rows.FindIndex(r => ChecklistRules.StateOf(_states, r.Config.Id) == ItemState.Empty);
        _activeIndex = firstEmpty >= 0 ? firstEmpty : _rows.Count - 1;
        PaintActive();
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
        SaveDraft();
        UpdateStageUi();
        ScheduleAuto();
    }

    // ---------- Сохранение ----------

    /// <summary>null — поле пустое (допустимо), -1 — введено не число, иначе процент.</summary>
    private int? Battery()
    {
        var text = _batteryBox.Text.Trim();
        if (text.Length == 0) return null;
        return int.TryParse(text, out var value) ? value : -1;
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
            UpdateStageUi();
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
        }
        finally
        {
            _loading = false;
        }
    }

    // ---------- Клавиатура (ТЗ на обновление чеклиста, раздел 4) ----------

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Key == Key.Escape)
        {
            // В текстовом поле Esc обрабатывает само поле (сворачивает комментарий);
            // на уровне окна Esc отменяет только ожидающий автоматический переход
            if (Keyboard.FocusedElement is TextBox) return;
            if (_autoTimer is not null)
            {
                CancelAutoByEsc();
                e.Handled = true;
            }
            return;
        }
        if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            TrySave();
            e.Handled = true;
            return;
        }
        // в полях ввода цифры и буквы — это текст, а не команды чеклиста
        if (Keyboard.FocusedElement is TextBox) return;
        if ((Keyboard.Modifiers & ModifierKeys.Control) != 0 ||
            (Keyboard.Modifiers & ModifierKeys.Alt) != 0) return; // системные сочетания не трогаем

        ItemState? pick = e.Key switch
        {
            Key.D1 or Key.NumPad1 => ItemState.Ok,
            Key.D2 or Key.NumPad2 => ItemState.Bad,
            Key.D3 or Key.NumPad3 => ItemState.Na,
            _ => null
        };
        if (pick is not null)
        {
            if (_activeIndex < 0 || _activeIndex >= _rows.Count) return;
            var row = _rows[_activeIndex];
            if (!row.Triplet.IsEnabled) return;
            if (pick.Value == ItemState.Na && !row.Config.AllowNa) return;
            row.Triplet.Set(row.Triplet.State == pick.Value ? ItemState.Empty : pick.Value, notify: true);
            e.Handled = true;
            return;
        }
        if (e.Key == Key.C)
        {
            // фокус в поле комментария текущего пункта (поле открывается, если закрыто)
            if (_activeIndex < 0 || _activeIndex >= _rows.Count) return;
            var row = _rows[_activeIndex];
            row.ShowComment(true);
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Enter)
        {
            // ручной переход вперёд, если этап заполнен (ТЗ разделы 4–5)
            if (StageComplete())
            {
                GoNext();
                e.Handled = true;
            }
            return;
        }
        if (e.Key == Key.Back)
        {
            if (_step > 0)
            {
                GoBack();
                e.Handled = true;
            }
        }
    }

    // ---------- Строка пункта ----------

    private sealed class ItemRow
    {
        private static readonly Brush ActiveBg = new SolidColorBrush(Color.FromRgb(0xF4, 0xF8, 0xFF));
        private static readonly Brush ActiveEdge = new SolidColorBrush(Color.FromRgb(0xB9, 0xD5, 0xFF));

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
                Padding = new Thickness(10, 8, 10, 8),
                BorderBrush = ChecklistUi.LineBrush,
                BorderThickness = new Thickness(0, 0, 0, 1),
                Background = Brushes.Transparent,
                CornerRadius = new CornerRadius(8)
            };
            Root.MouseLeftButtonDown += (_, _) =>
            {
                var index = window._rows.IndexOf(this);
                window.SetActiveRow(index);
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
            // Enter — комментарий готов: переход дальше (2.48);
            // Esc сворачивает поле комментария и возвращает фокус на кнопки пункта
            _commentBox.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter)
                {
                    window.OnCommentConfirmed(this);
                    e.Handled = true;
                    return;
                }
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

        /// <summary>Визуальное выделение активного пункта (ТЗ раздел 4:
        /// активный пункт должен быть визуально выделен).</summary>
        public void SetActive(bool active)
        {
            Root.Background = active ? ActiveBg : Brushes.Transparent;
            Root.BorderBrush = active ? ActiveEdge : ChecklistUi.LineBrush;
            Root.BorderThickness = active
                ? new Thickness(2)
                : new Thickness(0, 0, 0, 1);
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
}
