using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ServisLegko.Core.Checklist;

namespace RepairAlert;

/// <summary>
/// Общие элементы окон чеклиста «Приёмка устройства» и «Проверка после ремонта» (2.46).
/// Токены оформления — раздел 13 ТЗ. Окна чеклиста всегда светлые (ТЗ раздел 8: «светлая
/// тема в духе Apple»), поэтому кисти здесь свои фиксированные, а не Ui.* — они не меняются
/// от темы оформления программы, и белый текст на кнопках не может «потеряться».
/// </summary>
internal static class ChecklistUi
{
    private static Brush Frozen(string hex)
    {
        var brush = (SolidColorBrush)new BrushConverter().ConvertFrom(hex)!;
        brush.Freeze();
        return brush;
    }

    public static readonly Brush Bg = Frozen("#F5F5F7");            // фон окна
    public static readonly Brush CardBg = Frozen("#FFFFFF");         // карточка
    public static readonly Brush CardEdge = Frozen("#D2D2D7");       // рамка карточки
    public static readonly Brush AccentBrush = Frozen("#007AFF");    // главная кнопка, ссылки
    public static readonly Brush OkBrush = Frozen("#34C759");        // исправно / устранено
    public static readonly Brush BadBrush = Frozen("#FF3B30");       // неисправно / новый дефект
    public static readonly Brush WarnBrush = Frozen("#FF9500");      // предупреждение
    public static readonly Brush BadgeBrush = Frozen("#3A3A3C");     // бейдж «обязательно»
    public static readonly Brush TextBrush = Frozen("#1D1D1F");      // основной текст
    public static readonly Brush MutedBrush = Frozen("#6E6E73");     // вторичный текст
    public static readonly Brush FieldBg = Frozen("#F2F2F7");        // поля и невыбранные кнопки
    public static readonly Brush LineBrush = Frozen("#E5E5EA");      // разделители

    // Иконки Material Design Icons (Apache 2.0, pictogrammers.com) — те же, что в Ui.cs
    public const string IconComment =
        "M9,22A1,1 0 0,1 8,21V18H4A2,2 0 0,1 2,16V4C2,2.89 2.9,2 4,2H20A2,2 0 0,1 22,4V16A2,2 0 0,1 20,18H13.9" +
        "L10.2,21.71C10,21.9 9.75,22 9.5,22V22H9M10,16V19.08L13.08,16H20V4H4V16H10M6,7H18V9H6V7M6,11H15V13H6V11Z";
    public const string IconInfo =
        "M11,9H13V7H11M12,20C7.59,20 4,16.41 4,12C4,7.59 7.59,4 12,4C16.41,4 20,7.59 20,12" +
        "C20,16.41 16.41,20 12,20M12,2A10,10 0 0,0 2,12A10,10 0 0,0 12,22A10,10 0 0,0 22,12" +
        "A10,10 0 0,0 12,2M11,17H13V11H11V17Z";

    /// <summary>Значок состояния — у каждого состояния есть значок, не только цвет (ТЗ раздел 8).</summary>
    public static string Glyph(ItemState state) => state switch
    {
        ItemState.Ok => "✓",
        ItemState.Bad => "✕",
        ItemState.Na => "—",
        _ => ""
    };

    public static Brush BrushOf(ItemState state) => state switch
    {
        ItemState.Ok => OkBrush,
        ItemState.Bad => BadBrush,
        _ => MutedBrush
    };

    public static TextBlock MutedText(string text, double size = 12) => new()
    {
        Text = text,
        Foreground = MutedBrush,
        FontSize = size,
        TextWrapping = TextWrapping.Wrap
    };

    /// <summary>Поле ввода в токенах чеклиста (светлое независимо от темы программы).</summary>
    public static TextBox Field(string text = "") => new()
    {
        Text = text,
        Background = FieldBg,
        Foreground = TextBrush,
        CaretBrush = TextBrush,
        MinHeight = 34,
        FontSize = 13,
        Padding = new Thickness(10, 7, 10, 7)
    };

    /// <summary>Серая подсказка внутри пустого поля — исчезает при вводе и при фокусе
    /// (иначе курсор встаёт прямо на первую букву подсказки и они сливаются).
    /// Отступ подсказки повторяет отступ текста поля (Padding + рамка).</summary>
    public static Grid WithPlaceholder(TextBox box, string placeholder)
    {
        var hint = new TextBlock
        {
            Text = placeholder,
            Foreground = MutedBrush,
            FontSize = 13,
            IsHitTestVisible = false,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(11, 0, 0, 0)
        };
        void Sync() => hint.Visibility =
            box.Text.Length == 0 && !box.IsFocused ? Visibility.Visible : Visibility.Collapsed;
        box.TextChanged += (_, _) => Sync();
        box.GotFocus += (_, _) => Sync();
        box.LostFocus += (_, _) => Sync();
        Sync();
        var grid = new Grid();
        grid.Children.Add(box);
        grid.Children.Add(hint);
        return grid;
    }

    /// <summary>Векторная иконка из геометрии MDI.</summary>
    public static System.Windows.Shapes.Path Icon(string geometry, double size = 15, Brush? brush = null) => new()
    {
        Data = Geometry.Parse(geometry),
        Width = size,
        Height = size,
        Stretch = Stretch.Uniform,
        Fill = brush ?? MutedBrush,
        VerticalAlignment = VerticalAlignment.Center
    };
}

/// <summary>
/// Триплет состояния пункта чеклиста: ✓ исправно / ✕ неисправно / — не проверить.
/// Кнопки не меньше 36×28 px — возможна работа с сенсорного экрана (ТЗ раздел 8).
/// Повторное нажатие на выбранную кнопку снимает отметку (ТЗ раздел 6).
/// Используется в обоих окнах: в «Проверке после ремонта» левый триплет только для чтения.
/// </summary>
internal sealed class StateTriplet
{
    private readonly Button _ok;
    private readonly Button _bad;
    private readonly Button _na;
    private bool _enabled = true;

    /// <summary>Можно ли выбрать «— Не проверить» (у «Перезагрузки» — нельзя, ТЗ раздел 6).</summary>
    public bool NaAllowed { get; set; } = true;

    public ItemState State { get; private set; } = ItemState.Empty;

    /// <summary>Состояние изменилось (и от пользователя, и от программных правил вроде «Устройство не включается»).</summary>
    public event Action<ItemState>? Changed;

    public FrameworkElement Element { get; }

    public StateTriplet()
    {
        // Без всплывающих подсказок: над кнопками не должно всплывать «клавиша 1/2/3» —
        // про горячие клавиши написано в подзаголовке окна
        _ok = MakeButton(ItemState.Ok);
        _bad = MakeButton(ItemState.Bad);
        _na = MakeButton(ItemState.Na);
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        panel.Children.Add(_ok);
        _bad.Margin = new Thickness(6, 0, 0, 0);
        panel.Children.Add(_bad);
        _na.Margin = new Thickness(6, 0, 0, 0);
        panel.Children.Add(_na);
        Element = panel;
        Refresh();
    }

    private Button MakeButton(ItemState kind)
    {
        var button = new Button
        {
            MinWidth = 40,
            MinHeight = 32,
            Padding = new Thickness(6, 1, 6, 1),
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            Content = new TextBlock
            {
                Text = ChecklistUi.Glyph(kind),
                TextAlignment = TextAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
        // Цвет значка следует за цветом кнопки
        ((TextBlock)button.Content).SetBinding(TextBlock.ForegroundProperty,
            new System.Windows.Data.Binding(nameof(Button.Foreground)) { Source = button });
        button.Click += (_, _) =>
        {
            // повторное нажатие на выбранную кнопку снимает отметку
            Set(State == kind ? ItemState.Empty : kind, notify: true);
        };
        return button;
    }

    /// <summary>Установить состояние. notify=true — вызвать Changed (реакция окна: черновик, прогресс).</summary>
    public void Set(ItemState state, bool notify)
    {
        if (state == ItemState.Na && !NaAllowed) return;
        if (State == state) return;
        State = state;
        Refresh();
        if (notify) Changed?.Invoke(state);
    }

    public void SetEnabled(bool enabled)
    {
        _enabled = enabled;
        _ok.IsEnabled = enabled;
        _bad.IsEnabled = enabled;
        _na.IsEnabled = enabled && NaAllowed;
    }

    public bool IsEnabled => _enabled;

    /// <summary>Поставить фокус на триплет — автопереход к следующему пункту,
    /// чтобы клавиши 1/2/3 работали без мыши.</summary>
    public void FocusOk() => _ok.Focus();

    private void Refresh()
    {
        Paint(_ok, ItemState.Ok);
        Paint(_bad, ItemState.Bad);
        Paint(_na, ItemState.Na);
        _na.Visibility = NaAllowed ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Paint(Button button, ItemState kind)
    {
        var active = State == kind;
        button.Background = active ? ChecklistUi.BrushOf(kind) : ChecklistUi.FieldBg;
        button.Foreground = active ? Brushes.White : ChecklistUi.MutedBrush;
    }
}
