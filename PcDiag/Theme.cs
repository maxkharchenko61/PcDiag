using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace PcDiag;

/// <summary>
/// Центральное место настройки двух тем: тёмной «графит» и светлой «сталь».
///
/// Палитра построена по принципам Apple HIG: глубокий (или светлый) фон,
/// матовые поверхности-слои, спокойный текст и сдержанные акценты. Неон
/// намеренно убран: цвет появляется только у интерактивных элементов
/// при наведении и у температурных значений.
/// </summary>
public static class Theme
{
    /// <summary>
    /// Текущая тема: false — тёмная (по умолчанию), true — светлая.
    /// Все цвета ниже — свойства, поэтому любой OnPaint сразу видит
    /// актуальную палитру; уже созданные контролы перекрашивает MainForm.
    /// </summary>
    public static bool IsLightTheme { get; private set; }

    /// <summary>Переключает палитру (без перекраски контролов).</summary>
    public static void SetLightTheme(bool light) => IsLightTheme = light;

    /// <summary>Роли цветов — нужны для перекраски уже созданных контролов.</summary>
    public enum PaletteRole
    {
        Background,
        HeaderBackground,
        Surface,
        AccentViolet,
        AccentTeal,
        AccentGray,
        AccentIndigo,
        AccentSage,
        AccentRose,
        Success,
        Warning,
        Error,
        TemperatureCool,
        TemperatureWarm,
        TemperatureHot,
        TextPrimary,
        TextSecondary,
        TextMuted,
        TextOnAccent,
        Border,
        BorderSoft,
        BorderButton
    }

    /// <summary>Значение роли в тёмной палитре.</summary>
    public static Color Dark(PaletteRole role) => role switch
    {
        PaletteRole.Background       => Color.FromArgb(0x0B, 0x0E, 0x14),
        PaletteRole.HeaderBackground => Color.FromArgb(0x0B, 0x0E, 0x14),
        PaletteRole.Surface          => Color.FromArgb(0x16, 0x1B, 0x22),
        PaletteRole.AccentViolet     => Color.FromArgb(0x8B, 0x7C, 0xF6),
        PaletteRole.AccentTeal       => Color.FromArgb(0x5F, 0xB6, 0xAC),
        PaletteRole.AccentGray       => Color.FromArgb(0x8B, 0x95, 0xA5),
        PaletteRole.AccentIndigo     => Color.FromArgb(0x8C, 0x9B, 0xC9),
        PaletteRole.AccentSage       => Color.FromArgb(0x8F, 0xAE, 0x94),
        PaletteRole.AccentRose       => Color.FromArgb(0xC0, 0x8A, 0x93),
        PaletteRole.Success          => Color.FromArgb(0x86, 0xA9, 0x8F),
        PaletteRole.Warning          => Color.FromArgb(0xD8, 0xA9, 0x7A),
        PaletteRole.Error            => Color.FromArgb(0xD9, 0x7A, 0x7A),
        PaletteRole.TemperatureCool  => Color.FromArgb(0x9F, 0xB4, 0xCC),
        PaletteRole.TemperatureWarm  => Color.FromArgb(0xD8, 0xA9, 0x7A),
        PaletteRole.TemperatureHot   => Color.FromArgb(0xD9, 0x7A, 0x7A),
        PaletteRole.TextPrimary      => Color.FromArgb(0xE6, 0xEA, 0xF0),
        PaletteRole.TextSecondary    => Color.FromArgb(0x8B, 0x95, 0xA5),
        PaletteRole.TextMuted        => Color.FromArgb(0x66, 0x70, 0x7E),
        PaletteRole.TextOnAccent     => Color.FromArgb(0xFF, 0xFF, 0xFF),
        PaletteRole.Border           => Color.FromArgb(0x23, 0x2B, 0x36),
        PaletteRole.BorderSoft       => Color.FromArgb(0x1C, 0x23, 0x2D),
        PaletteRole.BorderButton     => Color.FromArgb(0x2B, 0x31, 0x3C),
        _ => Color.Magenta
    };

    /// <summary>
    /// Значение роли в светлой палитре: прохладное анодированное серебро
    /// (как корпус iPhone 6s Silver), почти белые карточки, графитовый
    /// текст и технологичный голубой акцент.
    /// </summary>
    public static Color Light(PaletteRole role) => role switch
    {
        PaletteRole.Background       => Color.FromArgb(0xD2, 0xD6, 0xDC),
        PaletteRole.HeaderBackground => Color.FromArgb(0xE4, 0xE7, 0xEC),
        PaletteRole.Surface          => Color.FromArgb(0xE4, 0xE7, 0xEC),
        PaletteRole.AccentViolet     => Color.FromArgb(0x02, 0x84, 0xC7),
        PaletteRole.AccentTeal       => Color.FromArgb(0x0D, 0x94, 0x88),
        PaletteRole.AccentGray       => Color.FromArgb(0x64, 0x74, 0x8B),
        PaletteRole.AccentIndigo     => Color.FromArgb(0x4F, 0x46, 0xE5),
        PaletteRole.AccentSage       => Color.FromArgb(0x16, 0xA3, 0x4A),
        PaletteRole.AccentRose       => Color.FromArgb(0xBE, 0x12, 0x3C),
        PaletteRole.Success          => Color.FromArgb(0x15, 0x80, 0x3D),
        PaletteRole.Warning          => Color.FromArgb(0xB4, 0x53, 0x09),
        PaletteRole.Error            => Color.FromArgb(0xDC, 0x26, 0x26),
        PaletteRole.TemperatureCool  => Color.FromArgb(0x03, 0x69, 0xA1),
        PaletteRole.TemperatureWarm  => Color.FromArgb(0xB4, 0x53, 0x09),
        PaletteRole.TemperatureHot   => Color.FromArgb(0xDC, 0x26, 0x26),
        PaletteRole.TextPrimary      => Color.FromArgb(0x0F, 0x17, 0x2A),
        PaletteRole.TextSecondary    => Color.FromArgb(0x64, 0x74, 0x8B),
        PaletteRole.TextMuted        => Color.FromArgb(0x7C, 0x8B, 0x9F),
        PaletteRole.TextOnAccent     => Color.FromArgb(0xFF, 0xFF, 0xFF),
        PaletteRole.Border           => Color.FromArgb(0xB8, 0xBF, 0xC9),
        PaletteRole.BorderSoft       => Color.FromArgb(0xB8, 0xBF, 0xC9),
        PaletteRole.BorderButton     => Color.FromArgb(0xB8, 0xBF, 0xC9),
        _ => Color.Magenta
    };

    public static Color ColorOf(PaletteRole role)
        => IsLightTheme ? Light(role) : Dark(role);

    // ─── ФОН И ПОВЕРХНОСТИ ───────────────────────────────────────────
    public static Color Background       => ColorOf(PaletteRole.Background);       // окно
    public static Color HeaderBackground => ColorOf(PaletteRole.HeaderBackground); // шапка
    public static Color CardBackground   => ColorOf(PaletteRole.Surface);          // карточки
    public static Color Surface          => CardBackground;                        // совместимость

    // ─── АКЦЕНТЫ ─────────────────────────────────────────────────────
    // В тёмной теме — благородный фиолетовый, в светлой — голубой.
    public static Color AccentViolet => ColorOf(PaletteRole.AccentViolet);
    public static Color AccentTeal   => ColorOf(PaletteRole.AccentTeal);
    public static Color AccentGray   => ColorOf(PaletteRole.AccentGray);
    public static Color AccentIndigo => ColorOf(PaletteRole.AccentIndigo);
    public static Color AccentSage   => ColorOf(PaletteRole.AccentSage);
    public static Color AccentRose   => ColorOf(PaletteRole.AccentRose);

    // ─── СЕМАНТИКА ───────────────────────────────────────────────────
    public static Color Success => ColorOf(PaletteRole.Success);
    public static Color Warning => ColorOf(PaletteRole.Warning);
    public static Color Error   => ColorOf(PaletteRole.Error);

    // ─── ТЕМПЕРАТУРА ─────────────────────────────────────────────────
    public static Color TemperatureCool => ColorOf(PaletteRole.TemperatureCool);
    public static Color TemperatureWarm => ColorOf(PaletteRole.TemperatureWarm);
    public static Color TemperatureHot  => ColorOf(PaletteRole.TemperatureHot);

    // ─── ТЕКСТ ───────────────────────────────────────────────────────
    public static Color TextPrimary   => ColorOf(PaletteRole.TextPrimary);
    public static Color TextSecondary => ColorOf(PaletteRole.TextSecondary);
    public static Color TextMuted     => ColorOf(PaletteRole.TextMuted);
    public static Color TextOnAccent  => ColorOf(PaletteRole.TextOnAccent);

    // ─── ГРАНИЦЫ ─────────────────────────────────────────────────────
    public static Color Border       => ColorOf(PaletteRole.Border);
    public static Color BorderSoft   => ColorOf(PaletteRole.BorderSoft);
    public static Color BorderButton => ColorOf(PaletteRole.BorderButton);

    /// <summary>
    /// Переводит цвет из любой палитры в текущую по его роли.
    /// Нужен для мгновенной перекраски уже созданных контролов:
    /// они хранят конкретные значения Color, а не роли.
    /// </summary>
    /// <param name="header">
    /// true — контрол находится в шапке: её фон в светлой теме светлее
    /// фона окна, поэтому Background/HeaderBackground разводятся по контексту.
    /// </param>
    public static Color Recolor(Color color, bool header = false)
    {
        if (color.A != 255) return color;

        bool bg      = Matches(color, PaletteRole.Background);
        bool headerBg = Matches(color, PaletteRole.HeaderBackground);
        bool surface = Matches(color, PaletteRole.Surface);

        if (bg || headerBg || surface)
        {
            if (header) return HeaderBackground;
            if (surface && !bg) return Surface;
            return Background;
        }

        foreach (var role in Enum.GetValues<PaletteRole>())
        {
            if (role is PaletteRole.Background
                    or PaletteRole.HeaderBackground
                    or PaletteRole.Surface)
                continue;

            if (Matches(color, role))
                return ColorOf(role);
        }

        return color;
    }

    private static bool Matches(Color color, PaletteRole role)
        => color == Dark(role) || color == Light(role);

    // ─── ШРИФТЫ ──────────────────────────────────────────────────────
    // Основа дизайн-системы — геометрический Bahnschrift: инженерный,
    // футуристичный характер. Если его нет на старой системе, включается
    // безопасный fallback: Segoe UI → Arial. Иерархию задают размер и
    // начертание, а не разные семейства.
    public static readonly string UiDisplayFamily = ResolveUiFont(
        "Bahnschrift", "Segoe UI", "Arial");

    public static readonly string UiTextFamily = UiDisplayFamily;

    /// <summary>Совместимость: основной интерфейсный шрифт.</summary>
    public static readonly string UiFontFamily = UiTextFamily;

    public static readonly Font FontTitle  = FontOfDisplay(26f, FontStyle.Bold);
    public static readonly Font FontH2     = FontOf(12f, FontStyle.Bold);
    public static readonly Font FontBody   = FontOf(10.5f);
    public static readonly Font FontDriver = FontOf(9.5f);
    public static readonly Font FontSmall  = FontOf(9f);
    public static readonly Font FontEmoji  = new("Segoe UI Emoji", 12f);
    // Символьный шрифт для компактных кнопок: монохромные глифы без
    // цветного fallback, в отличие от Segoe UI Emoji в малом размере.
    public static readonly Font FontSymbol = new("Segoe UI Symbol", 13f);

    // ─── ШРИФТЫ ЭКРАНОВ ──────────────────────────────────────────────
    public static readonly Font FontHero      = FontOfDisplay(32f, FontStyle.Bold);
    public static readonly Font FontHeroSmall = FontOf(15f, FontStyle.Bold);
    public static readonly Font FontCta       = FontOf(13f, FontStyle.Bold);
    public static readonly Font FontCategory  = FontOf(8.5f, FontStyle.Bold);
    public static readonly Font FontEmojiBig  = new("Segoe UI Emoji", 17f);

    /// <summary>Создаёт интерфейсный шрифт (Bahnschrift с fallback).</summary>
    public static Font FontOf(float size, FontStyle style = FontStyle.Regular)
        => new(UiTextFamily, size, style);

    /// <summary>Создаёт крупный заголовочный шрифт (Bahnschrift с fallback).</summary>
    public static Font FontOfDisplay(float size, FontStyle style = FontStyle.Regular)
        => new(UiDisplayFamily, size, style);

    /// <summary>
    /// Возвращает первое реально установленное семейство из списка.
    /// Проверка идёт по InstalledFontCollection, поэтому шрифт всегда существует.
    /// </summary>
    private static string ResolveUiFont(params string[] preferred)
    {
        try
        {
            using var installed = new InstalledFontCollection();

            foreach (var candidate in preferred)
            {
                foreach (var family in installed.Families)
                {
                    if (string.Equals(family.Name, candidate, StringComparison.OrdinalIgnoreCase))
                        return candidate;
                }
            }
        }
        catch
        {
            // System.Drawing.Text недоступен — используем безопасный fallback.
        }

        return "Segoe UI";
    }

    // ─── ПОИСКОВАЯ СИСТЕМА ───────────────────────────────────────────
    // Меняй здесь: "google" или "yandex"
    public const string SearchProvider = "google";

    /// <summary>Собирает URL поисковой выдачи по готовому запросу.</summary>
    public static string BuildSearchUrl(string query)
    {
        var q = Uri.EscapeDataString(query);
        return SearchProvider == "yandex"
            ? $"https://yandex.ru/search/?text={q}"
            : $"https://www.google.com/search?q={q}";
    }

    /// <summary>Цвет температуры по порогам нагрева.</summary>
    public static Color TemperatureColor(int? celsius) => celsius switch
    {
        null => TextMuted,
        >= 85 => TemperatureHot,
        >= 70 => TemperatureWarm,
        _     => TemperatureCool
    };

    /// <summary>Полупрозрачная версия цвета — удобно для hover-заливок.</summary>
    public static Color Alpha(Color c, int a) => Color.FromArgb(a, c.R, c.G, c.B);

    /// <summary>Плавное появление (0..1) — база для анимаций переключения экранов.</summary>
    public static Color Lerp(Color from, Color to, float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        return Color.FromArgb(
            (int)(from.R + (to.R - from.R) * t),
            (int)(from.G + (to.G - from.G) * t),
            (int)(from.B + (to.B - from.B) * t));
    }

    /// <summary>Тонкая двухслойная рамка — оставлена для совместимости.</summary>
    public static void DrawNeonBorder(Graphics g, Rectangle r, Color color)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var glow = new Pen(Alpha(color, 70), 1f);
        using var core = new Pen(color, 1f);
        g.DrawRectangle(glow, r.X - 1, r.Y - 1, r.Width + 1, r.Height + 1);
        g.DrawRectangle(core, r);
    }
}
