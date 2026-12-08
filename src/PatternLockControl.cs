using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using ServisLegko.Core;

namespace RepairAlert;

/// <summary>
/// Графический ключ Android (2.47): точки 3×3, линии со стрелками по направлению движения.
/// PatternLockDrawing рисует ключ на канве (просмотр в приёмке), PatternLockWindow —
/// диалог, где менеджер рисует ключ мышью. В заявку ключ уходит в поле пароля
/// с префиксом "pattern:" (см. ServisLegko.Core.PatternLockCode) — протокол не меняется.
/// Нумерация точек: 1 2 3 / 4 5 6 / 7 8 9.
/// </summary>
internal static class PatternLockDrawing
{
    public static Point CenterOf(int dot, double size)
    {
        var column = (dot - 1) % 3;
        var row = (dot - 1) / 3;
        return new Point(size * (0.2 + 0.3 * column), size * (0.2 + 0.3 * row));
    }

    public static double HitRadius(double size) => size * 0.13;

    private static double DotRadius(double size) => size * 0.05;

    /// <summary>Канва с готовым ключом (только просмотр).</summary>
    public static Canvas Build(IReadOnlyList<int> dots, double size, Brush inactive, Brush active, Brush lineBrush)
    {
        var canvas = new Canvas { Width = size, Height = size };
        DrawInto(canvas, dots, null, size, inactive, active, lineBrush);
        return canvas;
    }

    /// <summary>Полная перерисовка: линии со стрелками + точки поверх.
    /// tail — «хвост» к курсору во время рисования (в редакторе).</summary>
    public static void DrawInto(Canvas canvas, IReadOnlyList<int> dots, Point? tail, double size,
        Brush inactive, Brush active, Brush lineBrush)
    {
        canvas.Children.Clear();
        var radius = DotRadius(size);
        for (var i = 0; i + 1 < dots.Count; i++)
            AddArrow(canvas, CenterOf(dots[i], size), CenterOf(dots[i + 1], size), radius + 3, size, lineBrush);
        if (tail is { } tip && dots.Count > 0)
            AddArrow(canvas, CenterOf(dots[^1], size), tip, radius + 3, size, lineBrush,
                arrowHead: false, opacity: 0.5);
        for (var dot = 1; dot <= 9; dot++)
        {
            var visited = dots.Contains(dot);
            var ellipse = new Ellipse
            {
                Width = radius * 2,
                Height = radius * 2,
                Fill = visited ? active : Brushes.Transparent,
                Stroke = visited ? active : inactive,
                StrokeThickness = 2
            };
            var center = CenterOf(dot, size);
            Canvas.SetLeft(ellipse, center.X - radius);
            Canvas.SetTop(ellipse, center.Y - radius);
            canvas.Children.Add(ellipse);
        }
    }

    private static void AddArrow(Canvas canvas, Point from, Point to, double gap, double size,
        Brush brush, bool arrowHead = true, double opacity = 1.0)
    {
        var dx = to.X - from.X;
        var dy = to.Y - from.Y;
        var length = Math.Sqrt(dx * dx + dy * dy);
        if (length < gap * 2 + 1) return;
        var ux = dx / length;
        var uy = dy / length;
        var start = new Point(from.X + ux * gap, from.Y + uy * gap);
        var end = new Point(to.X - ux * gap, to.Y - uy * gap);
        canvas.Children.Add(Line(start, end, brush, 3, opacity));
        if (!arrowHead) return;
        // наконечник: два отрезка от кончика назад под ±35° к направлению линии
        var barb = size * 0.05;
        var cos = Math.Cos(35 * Math.PI / 180);
        var sin = Math.Sin(35 * Math.PI / 180);
        var nx = -ux;
        var ny = -uy;
        var barb1 = new Point(end.X + barb * (nx * cos - ny * sin), end.Y + barb * (nx * sin + ny * cos));
        var barb2 = new Point(end.X + barb * (nx * cos + ny * sin), end.Y + barb * (-nx * sin + ny * cos));
        canvas.Children.Add(Line(end, barb1, brush, 3, opacity));
        canvas.Children.Add(Line(end, barb2, brush, 3, opacity));
    }

    private static Line Line(Point from, Point to, Brush brush, double thickness, double opacity) => new()
    {
        X1 = from.X,
        Y1 = from.Y,
        X2 = to.X,
        Y2 = to.Y,
        Stroke = brush,
        StrokeThickness = thickness,
        Opacity = opacity,
        StrokeStartLineCap = PenLineCap.Round,
        StrokeEndLineCap = PenLineCap.Round
    };
}

/// <summary>Диалог «Графический ключ Android»: менеджер рисует ключ мышью
/// (зажать на первой точке и вести через остальные). Минимум 4 точки, как в Android.</summary>
internal sealed class PatternLockWindow : BaseWindow
{
    private const double CanvasSize = 240;

    private readonly List<int> _dots = new();
    private readonly Canvas _canvas;
    private readonly TextBlock _preview;
    private readonly TextBlock _hint;
    private readonly Button _done;
    private readonly Brush _inactive = Ui.Muted;
    private readonly Brush _active = Ui.Accent;
    private bool _drawing;
    private Point _mouse;

    /// <summary>Нарисованный ключ (null — отмена).</summary>
    public IReadOnlyList<int>? Result { get; private set; }

    /// <summary>Показать диалог. existing — ранее нарисованный ключ (редактирование).</summary>
    public static IReadOnlyList<int>? ShowFor(Window owner, IReadOnlyList<int>? existing = null)
    {
        var window = new PatternLockWindow(existing);
        window.Owner = owner;
        return window.ShowDialog() == true ? window.Result : null;
    }

    private PatternLockWindow(IReadOnlyList<int>? existing)
    {
        Ui.Prepare(this, "Графический ключ Android", 360, 520, 340, 500);
        ResizeMode = ResizeMode.NoResize;
        if (existing is { Count: > 0 }) _dots.AddRange(existing);

        var root = new StackPanel { Margin = new Thickness(20, 16, 20, 16) };
        root.Children.Add(new TextBlock
        {
            Text = "Графический ключ Android",
            FontSize = 17,
            FontWeight = FontWeights.SemiBold,
            Foreground = Ui.Ink
        });
        root.Children.Add(new TextBlock
        {
            Text = "Зажмите кнопку мыши на первой точке и ведите через остальные — как на телефоне. Минимум 4 точки.",
            FontSize = 12,
            Foreground = Ui.Muted,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 4, 0, 10)
        });

        _canvas = new Canvas
        {
            Width = CanvasSize,
            Height = CanvasSize,
            HorizontalAlignment = HorizontalAlignment.Center,
            Background = Brushes.Transparent
        };
        var frame = new Border
        {
            BorderBrush = Ui.Border,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Background = Ui.Surface,
            Padding = new Thickness(6),
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = _canvas
        };
        root.Children.Add(frame);

        _canvas.MouseLeftButtonDown += (_, e) =>
        {
            var dot = HitDot(e.GetPosition(_canvas));
            _dots.Clear();
            if (dot is null) return;
            _drawing = true;
            _canvas.CaptureMouse();
            _dots.Add(dot.Value);
            _mouse = e.GetPosition(_canvas);
            Redraw();
            e.Handled = true;
        };
        _canvas.MouseMove += (_, e) =>
        {
            if (!_drawing) return;
            _mouse = e.GetPosition(_canvas);
            var dot = HitDot(_mouse);
            if (dot is not null && !_dots.Contains(dot.Value))
                _dots.Add(dot.Value);
            Redraw();
        };
        _canvas.MouseLeftButtonUp += (_, _) =>
        {
            _drawing = false;
            _canvas.ReleaseMouseCapture();
            // короткие штрихи (1–3 точки) не считаются ключом — показываем подсказку
            Redraw();
        };

        _preview = new TextBlock
        {
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Foreground = Ui.Ink,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 10, 0, 0),
            MinHeight = 20
        };
        root.Children.Add(_preview);
        _hint = new TextBlock
        {
            FontSize = 11.5,
            Foreground = Ui.Warning,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 2, 0, 10),
            TextWrapping = TextWrapping.Wrap
        };
        root.Children.Add(_hint);

        var buttons = new Grid();
        buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var clear = Ui.ActionButton("Очистить", "WhiteButton");
        clear.MinWidth = 100;
        clear.Click += (_, _) =>
        {
            _dots.Clear();
            Redraw();
        };
        buttons.Children.Add(clear);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = Ui.ActionButton("Отмена", "WhiteButton");
        cancel.MinWidth = 90;
        cancel.Margin = new Thickness(0, 0, 8, 0);
        cancel.Click += (_, _) => DialogResult = false;
        _done = Ui.ActionButton("Готово", "PrimaryButton");
        _done.MinWidth = 90;
        _done.Click += (_, _) =>
        {
            if (_dots.Count < 4) return;
            Result = _dots.ToArray();
            DialogResult = true;
        };
        actions.Children.Add(cancel);
        actions.Children.Add(_done);
        Grid.SetColumn(actions, 2);
        buttons.Children.Add(actions);
        root.Children.Add(buttons);

        Content = root;
        Redraw();
    }

    private int? HitDot(Point position)
    {
        for (var dot = 1; dot <= 9; dot++)
        {
            var center = PatternLockDrawing.CenterOf(dot, CanvasSize);
            var dx = position.X - center.X;
            var dy = position.Y - center.Y;
            if (Math.Sqrt(dx * dx + dy * dy) <= PatternLockDrawing.HitRadius(CanvasSize)) return dot;
        }
        return null;
    }

    private void Redraw()
    {
        PatternLockDrawing.DrawInto(_canvas, _dots, _drawing ? _mouse : null, CanvasSize,
            _inactive, _active, _active);
        _preview.Text = _dots.Count > 0 ? string.Join(" → ", _dots) : "";
        _hint.Text = _dots.Count is >= 1 and < 4 ? "Ещё минимум " + (4 - _dots.Count) + " " + DotsWord(4 - _dots.Count) : "";
        _done.IsEnabled = _dots.Count >= 4;
    }

    private static string DotsWord(int n) => n == 1 ? "точка" : "точки";
}
