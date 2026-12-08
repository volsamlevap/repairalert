namespace ServisLegko.Core;

/// <summary>Графический ключ Android (2.47). В заявке едет в поле пароля с префиксом
/// "pattern:" — новых полей в протоколе нет, совместимость со старыми версиями не ломается.
/// Точки нумеруются 1–9 слева направо, сверху вниз:
/// 1 2 3
/// 4 5 6
/// 7 8 9</summary>
public static class PatternLockCode
{
    public const string Prefix = "pattern:";

    /// <summary>Значение для поля пароля: "pattern:1-2-5-8".</summary>
    public static string Encode(IEnumerable<int> dots) => Prefix + string.Join('-', dots);

    public static bool IsPattern(string? wire) =>
        wire is not null && wire.StartsWith(Prefix, StringComparison.Ordinal);

    /// <summary>Разобрать "pattern:1-2-5-8" в точки. false — это обычный пароль
    /// или строка с ошибкой. Точки должны быть 1–9 и не повторяться.</summary>
    public static bool TryParse(string? wire, out int[] dots)
    {
        dots = Array.Empty<int>();
        if (!IsPattern(wire)) return false;
        var body = wire![Prefix.Length..];
        if (body.Length == 0) return false;
        var parts = body.Split('-', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length < 2 || parts.Length > 9) return false;
        var parsed = new int[parts.Length];
        for (var i = 0; i < parts.Length; i++)
        {
            if (!int.TryParse(parts[i], out var dot) || dot < 1 || dot > 9) return false;
            parsed[i] = dot;
        }
        if (parsed.Distinct().Count() != parsed.Length) return false;
        dots = parsed;
        return true;
    }

    /// <summary>Человекочитаемый вид: "1 → 2 → 5 → 8". Не pattern-строка возвращается как есть.</summary>
    public static string Format(string? wire) =>
        TryParse(wire, out var dots) ? string.Join(" → ", dots) : wire ?? "";
}
