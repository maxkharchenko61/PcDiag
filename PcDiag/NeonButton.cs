using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace PcDiag;

/// <summary>Векторный глиф кнопки — рисуется кодом, без текстового символа.</summary>
public enum ButtonGlyph
{
    None,
    Minimize,
    Maximize,
    Restore,
    Close
}

/// <summary>
/// Лёгкая кастомная кнопка без DarkUI-отрисовки.
///
/// Наследуется напрямую от <see cref="Control"/>: базовый OnPaint не
/// вызывается, поэтому библиотечные блики, градиенты и внутренние линии
/// не попадают на поверхность. Кнопка рисует только матовую заливку,
/// тонкий контур и текст/векторную иконку по центру.
///
/// Системной рамки у контрола нет в принципе: это не <c>Button</c> и не
/// <c>ButtonBase</c>, поэтому <c>FlatStyle</c>/<c>BorderSize</c> не нужны.
/// Фокус не берётся, focus cue не рисуется, а цвет подложки дублируется
/// в <c>BackColor</c> — иначе по периметру остаётся 1px-«квадрат».
/// </summary>
public class NeonButton : Control
{
    private bool _down;
    private ButtonGlyph _glyph;
    private float _hoverAmount;
    private float _hoverTarget;

    // Плавная подсветка: таймер работает только во время hover-перехода.
    private readonly System.Windows.Forms.Timer _hoverTimer = new() { Interval = 15 };

    /// <summary>
    /// Векторная иконка для кнопок управления окном. В отличие от
    /// текстовых "—"/"✕", рисуется один раз в OnPaint.
    /// </summary>
    public ButtonGlyph Glyph
    {
        get => _glyph;
        set
        {
            if (_glyph == value) return;
            _glyph = value;
            Invalidate();
        }
    }

    /// <summary>Акцентный цвет hover-состояния.</summary>
    public Color Accent { get; set; } = Theme.AccentViolet;

    /// <summary>true — кнопка постоянно залита акцентом (главная CTA).</summary>
    public bool Filled { get; set; }

    private Color? _backFill;

    /// <summary>
    /// Цвет подложки. Должен совпадать с фоном контейнера, чтобы
    /// скруглённые углы не оставляли артефактов при перерисовке.
    ///
    /// Значение дублируется в <see cref="Control.BackColor"/>: Windows
    /// заливает им фон окна до нашей отрисовки, и если цвета расходятся,
    /// по периметру остаётся 1px-«квадрат» другого оттенка.
    /// </summary>
    public Color? BackFill
    {
        get => _backFill;
        set
        {
            if (_backFill == value) return;

            _backFill = value;

            if (value.HasValue)
                BackColor = value.Value;

            Invalidate();
        }
    }

    /// <summary>Радиус скругления углов: 6–8px для мелких, 10–12px для CTA.</summary>
    public int CornerRadius { get; set; } = 8;

    public NeonButton()
    {
        // UserPaint + двойная буферизация: фон и содержимое рисует только
        // OnPaint, без системной заливки и рамки.
        SetStyle(ControlStyles.AllPaintingInWmPaint
               | ControlStyles.UserPaint
               | ControlStyles.OptimizedDoubleBuffer
               | ControlStyles.ResizeRedraw, true);

        // Контрол не берёт фокус, не рисует focus cue и не имеет
        // системной рамки: это чистый Control, а не Button.
        SetStyle(ControlStyles.Selectable, false);

        BackColor = Theme.Surface;
        ForeColor = Theme.TextPrimary;
        Font      = Theme.FontH2;
        Cursor    = Cursors.Hand;
        TabStop   = false;

        _hoverTimer.Tick += (_, _) => AnimateHover();
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        _hoverTarget = 1f;
        _hoverTimer.Start();
        base.OnMouseEnter(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        _hoverTarget = 0f;
        _down        = false;
        _hoverTimer.Start();
        base.OnMouseLeave(e);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left)
        {
            _down = true;
            Invalidate();
        }

        base.OnMouseDown(e);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left)
        {
            _down = false;
            Invalidate();
        }

        base.OnMouseUp(e);
    }

    private void AnimateHover()
    {
        const float step = 0.14f;
        float diff = _hoverTarget - _hoverAmount;

        if (Math.Abs(diff) <= step)
        {
            _hoverAmount = _hoverTarget;
            _hoverTimer.Stop();
        }
        else
        {
            _hoverAmount += Math.Sign(diff) * step;
        }

        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        // Никакого base.OnPaint(e): он вернул бы библиотечные блики DarkUI.
        var g = e.Graphics;
        g.SmoothingMode     = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

        // 1. Фон родителя — чтобы пиксели вне скругления не «мусорили».
        //    Clear, а не FillRectangle: заливка по ClientRectangle в GDI+
        //    смещена на полпикселя и оставляла тёмный 1px-контур вокруг
        //    кнопки на фоне родителя.
        var parentBg = BackFill ?? Parent?.BackColor ?? Theme.Background;
        g.Clear(parentBg);

        // 2. Скруглённый контур через GraphicsPath (Ui.Rounded → AddArc).
        var bounds = new Rectangle(0, 0, Width - 1, Height - 1);
        using var path = Ui.Rounded(bounds, CornerRadius);

        float hover = _hoverAmount;
        Color fill, border, text;

        // Куда «загорается» контур и содержимое при наведении. В тёмной
        // теме — насыщенный фиолетовый, в светлой Silver-теме — глубокий
        // голубой #0077CC: исходный #0284C7 на серебре читается слабо.
        Color hoverAccent = Theme.IsLightTheme
            ? Color.FromArgb(0x00, 0x77, 0xCC)
            : Accent;

        // Нажатие — единственное состояние, в котором ghost-кнопка
        // заливается акцентом целиком. На hover фон остаётся матовым.
        Color pressAccent = Theme.IsLightTheme
            ? hoverAccent
            : Accent;

        if (Filled)
        {
            // Залитая CTA: в светлой теме синеет глубже, в тёмной — светлеет.
            Color hoverTone = Theme.IsLightTheme
                ? hoverAccent
                : Theme.Lerp(Accent, Color.White, 0.12f);

            fill = Theme.Lerp(Accent, hoverTone, hover);

            if (_down)
                fill = Theme.Lerp(fill, Color.Black, 0.16f);

            border = Theme.Lerp(Accent, Color.Black, 0.20f);

            // На залитой CTA контраст держит текст TextOnAccent,
            // поэтому подсветка мягкая: к белому, но не до конца.
            text = Theme.Lerp(Theme.TextOnAccent, Color.White, hover * 0.28f);
        }
        else
        {
            // Матовая нейтральная поверхность. В покое и на hover она
            // одинаковая: наведение подсвечивает только рамку и надпись.
            fill = Theme.Lerp(parentBg, Color.White, 0.045f);

            // Зажатие заливает кнопку акцентом, отпускание возвращает матовый тон.
            if (_down)
                fill = pressAccent;

            // Рамка и надпись загораются одним акцентом: у «ИНФО»,
            // «Заново», «FAQ» и кнопок окна это голубой в светлой теме.
            border = _down
                ? pressAccent
                : Theme.Lerp(Theme.BorderButton, hoverAccent, hover);

            text = _down
                ? Theme.TextOnAccent
                : Theme.Lerp(Theme.TextSecondary, hoverAccent, hover);
        }

        // 3. Сплошная заливка и аккуратная рамка. На hover контур
        //    утолщается до 1.5px и светится акцентом; в покое — 1px.
        using (var brush = new SolidBrush(fill))
            g.FillPath(brush, path);

        float stroke = 1f + 0.5f * Math.Max(hover, _down ? 1f : 0f);
        var strokeBounds = new Rectangle(1, 1, Width - 3, Height - 3);
        using (var strokePath = Ui.Rounded(strokeBounds, CornerRadius - 1))
        using (var pen = new Pen(border, stroke))
            g.DrawPath(pen, strokePath);

        // 4. Текст строго по центру. Рисуем только если он задан.
        if (!string.IsNullOrEmpty(Text))
        {
            TextRenderer.DrawText(g, Text, Font, ClientRectangle, text,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter
              | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        }

        if (Glyph == ButtonGlyph.None)
            return;

        // 5. Векторные иконки окна: минус, квадрат разворота, два квадрата
        //    восстановления и крестик по центру кнопки. Цвет тот же, что у
        //    надписи, — иконка «загорается» вместе с ней.
        Color iconColor = text;
        float cx = Width / 2f;
        float cy = Height / 2f;

        using var iconPen = new Pen(iconColor, 1.4f)
        {
            StartCap = LineCap.Round,
            EndCap   = LineCap.Round
        };

        if (Glyph == ButtonGlyph.Minimize)
        {
            g.DrawLine(iconPen, cx - 5f, cy, cx + 5f, cy);
        }
        else if (Glyph == ButtonGlyph.Maximize)
        {
            // Аккуратный квадратик разворота: чуть меньше кнопки,
            // с антиалиасингом и круглыми концами пера.
            const float side = 9f;
            g.DrawRectangle(iconPen,
                cx - side / 2f, cy - side / 2f, side, side);
        }
        else if (Glyph == ButtonGlyph.Restore)
        {
            // Два перекрывающихся квадратика: задний смещён вправо-вверх,
            // передний — влево-вниз. Смещение делится пополам, поэтому
            // общий bounding box иконки остаётся по центру кнопки.
            const float side = 7.6f;
            const float offset = 2.3f;

            var back = new RectangleF(
                cx - side / 2f + offset / 2f,
                cy - side / 2f - offset / 2f,
                side, side);

            g.DrawRectangle(iconPen, back.X, back.Y, back.Width, back.Height);

            var front = new RectangleF(
                cx - side / 2f - offset / 2f,
                cy - side / 2f + offset / 2f,
                side, side);

            using (var erase = new SolidBrush(fill))
                g.FillRectangle(erase, front.X, front.Y, front.Width, front.Height);

            g.DrawRectangle(iconPen, front.X, front.Y, front.Width, front.Height);
        }
        else
        {
            const float r = 4.5f;
            g.DrawLine(iconPen, cx - r, cy - r, cx + r, cy + r);
            g.DrawLine(iconPen, cx - r, cy + r, cx + r, cy - r);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _hoverTimer.Dispose();

        base.Dispose(disposing);
    }
}
