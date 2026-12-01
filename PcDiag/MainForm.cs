using System.Diagnostics;
using System.Drawing.Drawing2D;
using DarkUI.Controls;
using DarkUI.Data.Enums;
using DarkUI.Forms;

namespace PcDiag;

/// <summary>
/// Главное окно в стиле DarkUI: премиальный тёмный интерфейс,
/// монолитные карточки-плитки и сдержанные акценты.
/// </summary>
public partial class MainForm : DarkForm
{
    // ─── Экраны ─────────────────────────────────────────────────────────
    private readonly GamePanel _host          = new() { Dock = DockStyle.Fill };
    private readonly GamePanel _welcomeScreen = new() { Dock = DockStyle.Fill };
    private readonly GamePanel _scanScreen    = new() { Dock = DockStyle.Fill };
    private readonly GamePanel _resultScreen  = new() { Dock = DockStyle.Fill };

    /// <summary>
    /// Текущий видимый экран. Отдельное поле, потому что Control.Visible
    /// в конструкторе формы всегда false (не виден ещё родитель), а
    /// полосам ресайза нужно знать про шапку результатов уже тогда.
    /// </summary>
    private GamePanel? _currentScreen;

    // ─── Тема: переключатель живёт на стартовом экране ──────────────────
    private readonly ThemeToggleButton _themeToggle = new();

    // Авторская подпись на приветствии: рисуется вручную, чтобы цвет
    // был действительно полупрозрачным (обычный Label через GDI альфу теряет).
    private readonly WatermarkLabel _watermark = new();

    // ─── Справка FAQ: кнопка на приветствии и модальная карточка ────────
    private readonly NeonButton _faqButton = new();
    private readonly FaqOverlay _faq = new();

    // ─── Экран сканирования ─────────────────────────────────────────────
    private readonly ScanStatusLabel _scanStep = new();
    private readonly ProgressStrip _scanBar = new();
    private readonly System.Windows.Forms.Timer _animTimer = new() { Interval = 16 };
    private int _barPos;

    // ─── Результаты ─────────────────────────────────────────────────────
    private readonly FlowLayoutPanel _list = new();
    private readonly DarkLabel _summary = new();
    private int _itemCount;

    // ─── Кастомный скроллбар-«колесо» вместо системного ─────────────────
    private readonly Panel _listClip = new();              // вьюпорт с обрезкой
    private readonly WheelScrollBar _wheelBar = new();     // колесо справа
    private readonly System.Windows.Forms.Timer _scrollTimer = new() { Interval = 15 };
    private int _scrollOffset;    // фактическое смещение списка, px
    private int _scrollTarget;    // целевое смещение, px

    // ─── Live-температуры: таймер 1 Гц и виджеты на карточках ───────────
    private readonly System.Windows.Forms.Timer _tempTimer = new() { Interval = 1000 };
    private readonly Dictionary<string, List<TempGauge>> _tempGauges = new();
    private bool _tempBusy;

    private readonly ToolTip _tooltip = new();

    // HICON крупного и мелкого слоёв иконки, извлечённые из .exe
    // для WM_SETICON (освобождаются при закрытии окна).
    private readonly List<IntPtr> _windowIcons = new();

    // Кнопки управления окном: их область должна оставаться HTCLIENT,
    // иначе HTCAPTION в шапке превратит клик по ним в перетаскивание.
    private readonly List<Control> _captionButtons = new();

    // Кнопка разворота: глиф переключается между квадратом и «восстановлением».
    private readonly NeonButton _maximizeButton = new();

    // Невидимые полосы по периметру: дочерние панели закрывают края формы,
    // поэтому именно они передают WM_NCHITTEST в логику ресайза.
    private readonly List<ResizeStrip> _resizeStrips = new();

    private const int TitleBarHeight = 52;

    // Шапка экрана результатов: её высота нужна полосам ресайза, чтобы
    // справа и слева они красились в цвет шапки, а не в цвет окна.
    private const int ResultHeaderHeight = 96;

    /// <summary>Идёт интерактивное перетаскивание размера окна мышью.</summary>
    private bool _resizing;

    // Предыдущее состояние окна: нужно, чтобы отличить возврат из трея
    // от обычного изменения размера.
    private FormWindowState _lastState = FormWindowState.Normal;

    public MainForm()
    {
        // ── Окно без системной рамки: собственный заголовок DarkUI.
        //    Хит-тест краёв и перетаскивание берёт на себя DarkForm. ─────
        FormBorderStyle = FormBorderStyle.None;
        ControlBox      = false;
        MaximizeBox     = false;
        MinimizeBox     = false;
        // Иконка в системном заголовке не рисуется (его нет), но ShowIcon
        // заставляет WinForms отправить WM_SETICON — иначе панель задач
        // и Alt+Tab остаются с иконкой по умолчанию.
        ShowIcon        = true;

        StartPosition  = FormStartPosition.CenterScreen;
        Size           = new Size(1000, 720);
        MinimumSize    = new Size(840, 620);
        BackColor      = Theme.Background;
        ForeColor      = Theme.TextPrimary;
        DoubleBuffered = true;
        Text           = "PC Diagnostics";

        // Иконка окна — та же, что вшита в .exe через <ApplicationIcon>.
        // Собственный заголовок системную иконку не рисует, но свойство
        // нужно панели задач и Alt+Tab; в OnLoad крупный слой заменяется
        // на 256 px, чтобы не мылился при высоком DPI.
        try
        {
            Icon = System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        }
        catch
        {
            // Не удалось извлечь — останется иконка приложения по умолчанию.
        }

        // DarkForm по умолчанию добавляет Padding = 2px — вокруг контента
        // появлялась светлая полоска фона и эффект «окно в окне».
        // Шапка и список должны прижиматься к самым краям формы.
        Padding    = new Padding(0);
        FlatBorder = false;

        // Свой заголовок вместо стандартного DarkTitleBar
        TitleBarStyle = DarkTitleBarStyle.None;

        BuildWelcome();
        BuildScanScreen();
        BuildResultScreen();

        // ── Хост добавляется ПЕРВЫМ (Fill), шапка — ПОСЛЕДНЕЙ (Top):
        //    иначе Dock=Top перекрывается контентом. ───────────────────
        _host.Controls.Add(_resultScreen);
        _host.Controls.Add(_scanScreen);
        _host.Controls.Add(_welcomeScreen);

        // Модальная справка лежит поверх всех экранов, но внутри контента:
        // шапка окна с кнопками свернуть/закрыть остаётся доступной.
        _host.Controls.Add(_faq);
        _faq.Visible = false;

        Controls.Add(_host);
        Controls.Add(BuildTitleBar());
        AttachResizeStrips();

        // Live-температуры: тик раз в секунду обновляет только виджеты
        _tempTimer.Tick += async (_, _) => await RefreshTemperaturesAsync();

        ShowScreen(_welcomeScreen);
        _tempTimer.Start();
    }

    // ═══════════════════════════════════════════════════════════════════
    //  НАТИВНОЕ СКРУГЛЕНИЕ ОКНА  →  Windows 11 DWM API
    //
    //  Форма без системной рамки (FormBorderStyle.None), поэтому
    //  стандартное скругление Windows к ней не применяется.
    //  DWMWA_WINDOW_CORNER_PREFERENCE включает его принудительно:
    //  DWM обрезает клиентскую область по скруглённому контуру,
    //  сохраняя сглаживание и тень окна.
    // ═══════════════════════════════════════════════════════════════════

    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWCP_ROUND                   = 2; // аккуратное скругление (выбрано)
    private const int DWMWCP_ROUNDSMALL              = 3; // меньшее игровое скругление

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(
        IntPtr hwnd, int attribute, ref int value, int size);

    private const int SWP_NOSIZE       = 0x0001;
    private const int SWP_NOMOVE       = 0x0002;
    private const int SWP_NOZORDER     = 0x0004;
    private const int SWP_NOACTIVATE   = 0x0010;
    private const int SWP_FRAMECHANGED = 0x0020;

    [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(
        IntPtr hWnd, IntPtr hWndInsertAfter,
        int x, int y, int cx, int cy, uint flags);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr SendMessage(
        IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    private const int WM_SETICON  = 0x0080;
    private const int ICON_SMALL  = 0;
    private const int ICON_BIG    = 1;

    [System.Runtime.InteropServices.DllImport(
        "user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode,
        SetLastError = true)]
    private static extern uint PrivateExtractIcons(
        string file, int index, int cx, int cy,
        IntPtr[] icons, uint[] ids, uint count, uint flags);

    [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    /// <summary>Снимок окна в память — включая кастомные контролы и DWM-скругления.</summary>
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);

    // ─── Win32: полное отключение системной не-клиентской области ───────
    private const int WM_NCCALCSIZE       = 0x0083; // пересчёт non-client area
    private const int WM_NCHITTEST        = 0x0084; // выбор зоны окна под курсором
    private const int WM_NCPAINT          = 0x0085; // отрисовка рамки/заголовка
    private const int WM_NCACTIVATE       = 0x0086; // активная/неактивная рамка
    private const int WM_NCUAHDRAWCAPTION = 0x00AE; // themed-отрисовка заголовка
    private const int WM_NCUAHDRAWFRAME   = 0x00AF; // themed-отрисовка рамки
    private const int WM_MOUSEWHEEL       = 0x020A; // колесо мыши
    private const int WM_NCLBUTTONDOWN    = 0x00A1; // старт системного ресайза
    private const int WM_NCLBUTTONDBLCLK  = 0x00A3; // двойной клик по шапке

    // Коды WM_NCHITTEST: зоны, за которые окно можно растягивать,
    // и системная зона заголовка для перетаскивания.
    private const int HTCLIENT        = 1;
    private const int HTCAPTION       = 2;
    private const int HTLEFT          = 10;
    private const int HTRIGHT         = 11;
    private const int HTTOP           = 12;
    private const int HTTOPLEFT       = 13;
    private const int HTTOPRIGHT      = 14;
    private const int HTBOTTOM        = 15;
    private const int HTBOTTOMLEFT    = 16;
    private const int HTBOTTOMRIGHT   = 17;

    // Ширина невидимой зоны ресайза у краёв окна.
    private const int ResizeBorder = 6;

    private const int WS_CAPTION    = 0x00C00000; // WS_BORDER | WS_DLGFRAME
    private const int WS_THICKFRAME = 0x00040000; // стандартная рамка ресайза

    /// <summary>
    /// Окно без системной шапки, но с рамкой ресайза. WS_THICKFRAME
    /// возвращён намеренно: без него Windows не запускает изменение
    /// размера по HT-кодам. WS_CAPTION при этом вырезан, а
    /// WM_NCCALCSIZE обнуляет non-client area — белая рамка не рисуется.
    ///
    /// WS_EX_COMPOSITED здесь намеренно НЕ включается: на части связок
    /// GPU/разрешений он блокировал перерисовку правой и нижней области
    /// при развороте на весь экран. Плавность даёт DoubleBuffered у формы
    /// и карточек.
    /// </summary>
    protected override CreateParams CreateParams
    {
        get
        {
            CreateParams cp = base.CreateParams;

            cp.Style &= ~WS_CAPTION;
            cp.Style |=  WS_THICKFRAME;

            return cp;
        }
    }

    /// <summary>
    /// Полностью отключает системную не-клиентскую область на уровне Win32:
    /// шапки и рамок у окна физически нет, поэтому ОС не может их нарисовать.
    /// </summary>
    protected override void WndProc(ref Message m)
    {
        switch (m.Msg)
        {
            // 0. Хит-тест кастомного оформления: 6px у краёв и углов —
            //    ресайз, верхняя панель — HTCAPTION для перетаскивания,
            //    кнопки окна и остальной клиент — HTCLIENT.
            case WM_NCHITTEST:
            {
                int hit = HitTestChrome(m.LParam);
                if (hit != HTCLIENT)
                {
                    m.Result = (IntPtr)hit;
                    return;
                }
                break;
            }

            // Двойной клик по кастомной шапке — Maximize / Restore.
            // HTCAPTION забирает мышь у дочерних панелей, поэтому событие
            // приходит на уровне non-client, а не как DoubleClick контрола.
            case WM_NCLBUTTONDBLCLK when HitTestChrome(m.LParam) == HTCAPTION:
                ToggleMaximize();
                m.Result = IntPtr.Zero;
                return;

            // Колесо мыши: крутим список, даже если фокус на другом контроле.
            // WinForms шлёт WM_MOUSEWHEEL окну с фокусом, а нам нужно, чтобы
            // оно работало над всей областью списка.
            case WM_MOUSEWHEEL when IsOverList(m.LParam):
                HandleWheel(unchecked((short)((long)m.WParam >> 16)));
                m.Result = IntPtr.Zero;
                return;

            // 1. Обнуляем non-client area: клиентская зона занимает всё окно.
            //    Без этого Windows оставляет полосу под заголовок и рисует её.
            case WM_NCCALCSIZE when m.WParam != IntPtr.Zero:
                m.Result = IntPtr.Zero;
                return;

            // 2. Запрещаем ОС рисовать и перерисовывать рамку при активации.
            case WM_NCPAINT:
            case WM_NCACTIVATE:
                m.Result = (IntPtr)1;   // «рамка уже отрисована»
                return;

            // 3. UxTheme дополнительно рисует caption/frame мимо WM_NCPAINT —
            //    именно это даёт белую шапку поверх DarkUI при кликах.
            case WM_NCUAHDRAWCAPTION:
            case WM_NCUAHDRAWFRAME:
                m.Result = IntPtr.Zero;
                return;
        }

        base.WndProc(ref m);
    }

    /// <summary>
    /// Определяет зону окна по экранным координатам из lParam сообщения
    /// WM_NCHITTEST. Сначала — 6px края и углы для ресайза (в нормальном
    /// состоянии), затем верхняя панель — HTCAPTION для перетаскивания.
    /// Кнопки «свернуть/закрыть» всегда остаются HTCLIENT.
    /// </summary>
    private int HitTestChrome(IntPtr lParam)
    {
        long packed = (long)lParam;
        int sx = unchecked((short)(packed & 0xFFFF));
        int sy = unchecked((short)((packed >> 16) & 0xFFFF));

        var p = PointToClient(new Point(sx, sy));

        if (WindowState == FormWindowState.Normal)
        {
            int w = ClientSize.Width;
            int h = ClientSize.Height;

            bool left   = p.X < ResizeBorder;
            bool right  = p.X >= w - ResizeBorder;
            bool top    = p.Y < ResizeBorder;
            bool bottom = p.Y >= h - ResizeBorder;

            if (top && left)     return HTTOPLEFT;
            if (top && right)    return HTTOPRIGHT;
            if (bottom && left)  return HTBOTTOMLEFT;
            if (bottom && right) return HTBOTTOMRIGHT;
            if (left)            return HTLEFT;
            if (right)           return HTRIGHT;
            if (top)             return HTTOP;
            if (bottom)          return HTBOTTOM;
        }

        // Кастомная шапка: тянем окно за любую её точку, кроме кнопок
        // управления. При maximized HTCAPTION даёт штатное восстановление
        // окна перетаскиванием.
        if (p.Y >= 0 && p.Y < TitleBarHeight && !IsOverCaptionButton(sx, sy))
            return HTCAPTION;

        return HTCLIENT;
    }

    /// <summary>Курсор находится над кнопкой «свернуть» или «закрыть»?</summary>
    private bool IsOverCaptionButton(int screenX, int screenY)
    {
        var point = new Point(screenX, screenY);

        foreach (var button in _captionButtons)
        {
            if (button.IsDisposed || !button.Visible) continue;

            if (button.RectangleToScreen(button.ClientRectangle).Contains(point))
                return true;
        }

        return false;
    }

    /// <summary>
    /// Создаёт четыре тонкие полосы по периметру. Контент прижат к краям,
    /// поэтому дочерние панели перекрывают форму; полосы принимают мышь
    /// у края и запускают системный ресайз от имени формы.
    /// </summary>
    private void AttachResizeStrips()
    {
        var left   = new ResizeStrip(this, ResizeEdge.Left);
        var right  = new ResizeStrip(this, ResizeEdge.Right);
        var bottom = new ResizeStrip(this, ResizeEdge.Bottom);
        var top    = new ResizeStrip(this, ResizeEdge.Top);

        _resizeStrips.Add(left);
        _resizeStrips.Add(right);
        _resizeStrips.Add(bottom);
        _resizeStrips.Add(top);

        foreach (var strip in _resizeStrips)
            Controls.Add(strip);

        // Углы должны принадлежать верхней/нижней полосе, а не боковым:
        // так hit-test вернёт HTTOPLEFT/HTBOTTOMRIGHT, а не просто край.
        left.BringToFront();
        right.BringToFront();
        bottom.BringToFront();
        top.BringToFront();

        LayoutResizeStrips();
    }

    /// <summary>Раскладывает полосы ресайза по актуальному размеру окна.</summary>
    private void LayoutResizeStrips()
    {
        if (_resizeStrips.Count == 0) return;

        int w = ClientSize.Width;
        int h = ClientSize.Height;
        int b = ResizeBorder;

        // Верхняя зона, которая на самом деле шапка: панель заголовка,
        // а на экране результатов — ещё и шапка списка. Боковые полосы
        // красятся в цвет шапки на эту высоту, иначе справа и слева
        // остаётся вертикальная полоса цвета окна.
        int headerBottom = TitleBarHeight
                         + (ReferenceEquals(_currentScreen, _resultScreen)
                             ? ResultHeaderHeight
                             : 0);

        foreach (var strip in _resizeStrips)
        {
            strip.Bounds = strip.Edge switch
            {
                ResizeEdge.Left   => new Rectangle(0, 0, b, h),
                ResizeEdge.Right  => new Rectangle(w - b, 0, b, h),
                ResizeEdge.Top    => new Rectangle(0, 0, w, b),
                ResizeEdge.Bottom => new Rectangle(0, h - b, w, b),
                _                 => Rectangle.Empty
            };

            strip.HeaderHeight = strip.Edge is ResizeEdge.Left or ResizeEdge.Right
                ? headerBottom
                : 0;
            strip.HeaderColor  = Theme.HeaderBackground;
            strip.Invalidate();
        }
    }

    /// <summary>Hit-test полосы ресайза — та же логика, что у формы.</summary>
    internal int ResolveHitTest(Point screenPoint) => HitTestChrome(PackPoint(screenPoint));

    /// <summary>Курсор для HT-кода: стрелки/диагонали на краях и углах.</summary>
    internal static Cursor CursorForHit(int hit) => hit switch
    {
        HTLEFT or HTRIGHT              => Cursors.SizeWE,
        HTTOP or HTBOTTOM              => Cursors.SizeNS,
        HTTOPLEFT or HTBOTTOMRIGHT     => Cursors.SizeNWSE,
        HTTOPRIGHT or HTBOTTOMLEFT     => Cursors.SizeNESW,
        _                              => Cursors.Default
    };

    /// <summary>
    /// Запускает системный цикл изменения размера от имени формы.
    /// Это надёжнее возврата HT-кода из дочерней полосы: Windows
    /// растягивает именно top-level окно с WS_THICKFRAME.
    /// </summary>
    internal void BeginChromeResize(Point screenPoint)
    {
        var lParam = PackPoint(screenPoint);
        int hit = HitTestChrome(lParam);
        if (hit == HTCLIENT || hit == HTCAPTION) return;

        ReleaseCapture();
        SendMessage(Handle, WM_NCLBUTTONDOWN, (IntPtr)hit, lParam);
    }

    private static IntPtr PackPoint(Point p)
        => (IntPtr)(((long)(p.Y & 0xFFFF) << 16) | (uint)(p.X & 0xFFFF));

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);

        // Жёстко фиксируем безрамочный режим после инициализации окна
        // и сразу пересчитываем non-client area.
        if (FormBorderStyle != FormBorderStyle.None)
            FormBorderStyle = FormBorderStyle.None;

        EnsureCustomChrome(recalcFrame: true);

        // WinForms выставляет свой HICON уже после OnHandleCreated,
        // поэтому многослойную иконку ставим здесь: крупный слой — для
        // Alt+Tab, мелкий — для панели задач.
        ApplyWindowIcons();
    }

    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);

        // Гарантия: после получения фокуса рамка и DWM-скругление на месте.
        EnsureCustomChrome(recalcFrame: false);
    }

    protected override void OnDeactivate(EventArgs e)
    {
        base.OnDeactivate(e);

        // При потере фокуса Windows пытается нарисовать неактивную шапку.
        EnsureCustomChrome(recalcFrame: false);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);

        // Handle уже существует — можно применять атрибут DWM.
        // На Windows 10 вызов не поддерживается и просто ничего не делает.
        ApplyRoundedCorners();
    }

    /// <summary>
    /// WinForms ставит один HICON в оба слота (ICON_BIG/ICON_SMALL),
    /// поэтому крупный и мелкий берём из многослойного app.ico напрямую:
    /// 256 px не мылится в Alt+Tab при высоком DPI, 32 px остаётся
    /// чётким в панели задач.
    /// </summary>
    private void ApplyWindowIcons()
    {
        SetWindowIconLayer(ICON_BIG, 256);
        SetWindowIconLayer(ICON_SMALL, 32);
    }

    private void SetWindowIconLayer(int layer, int size)
    {
        var icons = new IntPtr[1];
        var ids   = new uint[1];

        if (PrivateExtractIcons(Application.ExecutablePath, 0, size, size,
                                icons, ids, 1, 0) == 0 ||
            icons[0] == IntPtr.Zero)
        {
            return;
        }

        SendMessage(Handle, WM_SETICON, (IntPtr)layer, icons[0]);
        _windowIcons.Add(icons[0]);
    }

    private void ApplyRoundedCorners()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)) return;

        try
        {
            int preference = DWMWCP_ROUND;
            DwmSetWindowAttribute(
                Handle,
                DWMWA_WINDOW_CORNER_PREFERENCE,
                ref preference,
                sizeof(int));
        }
        catch (DllNotFoundException)
        {
            // dwmapi.dll отсутствует — остаётся прямоугольное окно
        }
        catch (EntryPointNotFoundException)
        {
            // старая версия Windows — атрибут не поддерживается
        }
    }

    /// <summary>
    /// Принудительная раскладка и перерисовка при изменении клиентской
    /// области. Без этого безрамочное окно после Maximize на части
    /// конфигураций GPU/разрешений не перерисовывало правую и нижнюю
    /// части: карточки и кнопки появлялись только после наведения курсора.
    /// </summary>
    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);

        // Во время конструктора базового DarkForm поля ещё не созданы.
        if (!IsHandleCreated || _resizeStrips is null || _maximizeButton is null)
            return;

        LayoutResizeStrips();

        // Во время интерактивного перетаскивания раскладку не трогаем:
        // её один раз выполнит OnResizeEnd, иначе окно «плывёт».
        if (_resizing) return;

        // В свёрнутом состоянии клиентская область нулевая — нечего считать.
        if (WindowState == FormWindowState.Minimized) return;

        // Контейнеры должны получить новый ClientSize до расчёта ширин
        // карточек: _listClip растянут Dock = Fill.
        PerformLayout();

        SyncMaximizeButton();

        // Ширины карточек, позиция списка и кастомного скроллбара.
        ResizeCards();
        ClampScroll();
        SyncWheelBar();

        // Принудительная перерисовка всего дерева: ни одна карточка и ни
        // одна кнопка не должны оставаться невидимыми до наведения мыши.
        PerformLayout();
        Invalidate(true);
        Update();
    }

    /// <summary>
    /// Синхронизирует глиф и подпись кнопки разворота с состоянием окна:
    /// обычный режим — квадрат, Maximized — два квадратика восстановления.
    /// </summary>
    private void SyncMaximizeButton()
    {
        bool maximized = WindowState == FormWindowState.Maximized;

        _maximizeButton.Glyph = maximized
            ? ButtonGlyph.Restore
            : ButtonGlyph.Maximize;

        _maximizeButton.AccessibleName = maximized
            ? "Восстановить"
            : "Развернуть";
    }

    /// <summary>
    /// Переключает окно между обычным размером и полным экраном.
    /// MaximizedBounds ограничивает разворот рабочей областью монитора,
    /// поэтому безрамочное окно не перекрывает панель задач Windows
    /// и не выходит за края экрана.
    /// </summary>
    private void ToggleMaximize()
    {
        if (WindowState == FormWindowState.Maximized)
        {
            WindowState = FormWindowState.Normal;
        }
        else
        {
            MaximizedBounds = Screen.FromHandle(Handle).WorkingArea;
            WindowState = FormWindowState.Maximized;
        }

        SyncMaximizeButton();
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);

        // DarkForm.Resize_Form() заново ставит Padding = 2 (8 при максимизации).
        // Сбрасываем после базовой обработки, чтобы внешняя рамка не вернулась.
        if (Padding != Padding.Empty)
            Padding = Padding.Empty;

        LayoutResizeStrips();

        var state = WindowState;

        // Восстановление из свёрнутого состояния (трей / панель задач):
        // Windows пересчитывает non-client area и возвращает стандартную
        // шапку поверх DarkUI. Возвращаем кастомное оформление.
        if (_lastState == FormWindowState.Minimized && state == FormWindowState.Normal)
            RestoreCustomChrome();
        else if (state != _lastState && state != FormWindowState.Minimized)
            ApplyRoundedCorners();   // maximize / restore меняет контур окна

        SyncMaximizeButton();
        _lastState = state;
    }

    // ─── Производительность при растягивании окна ───────────────────────
    //  WM_ENTERSIZEMOVE / WM_EXITSIZEMOVE. Пока пользователь тянет границу,
    //  раскладка списка заморожена: ширины карточек и позиции шапок
    //  пересчитываются один раз в конце, а не на каждый пиксель.

    protected override void OnResizeBegin(EventArgs e)
    {
        base.OnResizeBegin(e);

        _resizing = true;
        _list.SuspendLayout();
        _listClip.SuspendLayout();
    }

    protected override void OnResizeEnd(EventArgs e)
    {
        base.OnResizeEnd(e);

        if (!_resizing) return;

        _resizing = false;

        // Снимаем заморозку раскладки, но саму раскладку выполняем ниже —
        // уже с новыми ширинами карточек (ResizeCards сам вызовет layout).
        _listClip.ResumeLayout(false);
        _list.ResumeLayout(false);

        ResizeCards();
        ClampScroll();
        SyncWheelBar();

        Invalidate(true);
        Update();
    }

    /// <summary>
    /// Возвращает окну кастомное оформление после Restore:
    /// системная шапка Windows не должна перекрывать шапку DarkUI.
    /// </summary>
    private void RestoreCustomChrome()
    {
        EnsureCustomChrome(recalcFrame: true);

        // Полная перерисовка кастомной шапки и контента DarkUI.
        Invalidate(true);
        Update();
    }

    /// <summary>
    /// Приводит окно к кастомному виду: без системной рамки и заголовка,
    /// контент от края до края, скругление DWM включено.
    /// </summary>
    /// <param name="recalcFrame">
    /// true — дополнительно пересчитать non-client area (WM_NCCALCSIZE).
    /// Нужно после Restore из свёрнутого состояния; при смене фокуса
    /// достаточно лёгкой проверки без лишней перерисовки.
    /// </param>
    private void EnsureCustomChrome(bool recalcFrame)
    {
        if (!IsHandleCreated) return;

        // 1. Рамка и заголовок — снова наши, без системного caption.
        if (FormBorderStyle != FormBorderStyle.None)
            FormBorderStyle = FormBorderStyle.None;

        if (TitleBarStyle != DarkTitleBarStyle.None)
            TitleBarStyle = DarkTitleBarStyle.None;

        if (ControlBox)
        {
            ControlBox  = false;
            MaximizeBox = false;
            MinimizeBox = false;
        }

        // 2. Контент по-прежнему прижат к краям формы.
        if (Padding != Padding.Empty)
            Padding = Padding.Empty;

        // 3. Пересчёт non-client area (WM_NCCALCSIZE): после Restore окно
        //    получает обратно WS_CAPTION и рисует системную шапку.
        if (recalcFrame)
        {
            SetWindowPos(Handle, IntPtr.Zero, 0, 0, 0, 0,
                SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
        }

        // 4. DWM-скругление сбрасывается при смене состояния/фокуса окна.
        ApplyRoundedCorners();
    }

    // ═══════════════════════════════════════════════════════════════════
    //  ШАПКА ПРИЛОЖЕНИЯ (DarkSectionPanel без рамки)
    // ═══════════════════════════════════════════════════════════════════
    private Control BuildTitleBar()
    {
        // Шапка в тон фону: окно читается как одна поверхность,
        // а границу задаёт только тонкая hairline-линия.
        var bar = new GamePanel
        {
            Dock           = DockStyle.Top,
            Height         = TitleBarHeight,
            BackColor      = Ui.HeaderBar,
            DrawBottomLine = true,
            LineColor      = Ui.Hairline,
            InnerPadding   = new Padding(30, 6, 12, 6),
        };

        var grid = new TableLayoutPanel
        {
            Dock        = DockStyle.Fill,
            ColumnCount = 4,
            RowCount    = 1,
            BackColor   = Ui.HeaderBar,
            Margin      = new Padding(0),
        };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));  // бренд
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 42f));  // свернуть
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 42f));  // развернуть
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 42f));  // закрыть

        var brand = new DarkLabel
        {
            Text      = "PC Diagnostics",
            Font      = Ui.FontBrand,
            ForeColor = Theme.TextPrimary,
            AutoSize  = false,
            Dock      = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft,
            BackColor = Ui.HeaderBar,
            Margin    = new Padding(0),
        };

        var minimize = new NeonButton
        {
            Text           = "",              // иконка рисуется вектором в OnPaint
            Glyph          = ButtonGlyph.Minimize,
            AccessibleName = "Свернуть",
            Accent         = Theme.AccentViolet,
            BackFill       = Ui.HeaderBar,
            CornerRadius   = 8,
            Size           = new Size(34, 28),
            Anchor         = AnchorStyles.Right,
            Margin         = new Padding(0, 0, 2, 0),
        };
        minimize.Click += (_, _) => WindowState = FormWindowState.Minimized;

        // Разворот/восстановление — та же кнопка, что «свернуть» и «закрыть»:
        // размер 34×28, радиус 8, матовый фон и акцентный hover.
        _maximizeButton.Text           = "";
        _maximizeButton.Glyph          = ButtonGlyph.Maximize;
        _maximizeButton.AccessibleName = "Развернуть";
        _maximizeButton.Accent         = Theme.AccentViolet;
        _maximizeButton.BackFill       = Ui.HeaderBar;
        _maximizeButton.CornerRadius   = 8;
        _maximizeButton.Size           = new Size(34, 28);
        _maximizeButton.Anchor         = AnchorStyles.Right;
        _maximizeButton.Margin         = new Padding(0, 0, 2, 0);
        _maximizeButton.Click         += (_, _) => ToggleMaximize();

        var close = new NeonButton
        {
            Text           = "",              // иконка рисуется вектором в OnPaint
            Glyph          = ButtonGlyph.Close,
            AccessibleName = "Закрыть",
            Accent         = Theme.AccentViolet,
            BackFill       = Ui.HeaderBar,
            CornerRadius   = 8,
            Size           = new Size(34, 28),
            Anchor         = AnchorStyles.Right,
            Margin         = new Padding(0),
        };
        close.Click += (_, _) => Close();

        _captionButtons.Add(minimize);
        _captionButtons.Add(_maximizeButton);
        _captionButtons.Add(close);

        grid.Controls.Add(brand,           0, 0);
        grid.Controls.Add(minimize,        1, 0);
        grid.Controls.Add(_maximizeButton, 2, 0);
        grid.Controls.Add(close,           3, 0);

        // Перетаскивание окна за шапку
        MouseEventHandler drag = (_, e) =>
        {
            if (e.Button == MouseButtons.Left) Drag(this, e);
        };
        bar.MouseDown    += drag;
        grid.MouseDown   += drag;
        brand.MouseDown  += drag;

        // Двойной клик по шапке разворачивает и восстанавливает окно.
        // WndProc дополнительно обрабатывает WM_NCLBUTTONDBLCLK: HTCAPTION
        // обычно забирает мышь у дочерних панелей до события DoubleClick.
        EventHandler toggleMax = (_, _) => ToggleMaximize();
        bar.DoubleClick   += toggleMax;
        grid.DoubleClick  += toggleMax;
        brand.DoubleClick += toggleMax;

        bar.Controls.Add(grid);
        return bar;
    }

    // ═══════════════════════════════════════════════════════════════════
    //  ЭКРАН 1: ПРИВЕТСТВИЕ
    // ═══════════════════════════════════════════════════════════════════
    private void BuildWelcome()
    {
        _welcomeScreen.BackColor = Theme.Background;

        var grid = new TableLayoutPanel
        {
            Dock        = DockStyle.Fill,
            ColumnCount = 1,
            RowCount    = 7,
            BackColor   = Theme.Background,
            Padding     = new Padding(48),
        };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 50f));  // распорка
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));      // overline
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));      // заголовок
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));      // подзаголовок
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));      // тех-подпись
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));      // кнопка
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 50f));  // распорка

        var overline = new DarkLabel
        {
            Text      = "PC DIAGNOSTICS",
            Font      = Theme.FontCategory,
            ForeColor = Theme.TextMuted,
            AutoSize  = false,
            Height    = 18,
            Dock      = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleCenter,
            BackColor = Theme.Background,
            Margin    = new Padding(0, 0, 0, 14),
        };

        var title = new DarkLabel
        {
            Text      = "Системный сканер",
            Font      = Theme.FontHero,
            ForeColor = Theme.TextPrimary,
            AutoSize  = false,
            Height    = 68,
            Dock      = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleCenter,
            BackColor = Theme.Background,
            Margin    = new Padding(0),
        };

        var subtitle = new DarkLabel
        {
            Text      = "Анализ комплектующих и версий драйверов",
            Font      = Theme.FontBody,
            ForeColor = Theme.TextSecondary,
            AutoSize  = false,
            Height    = 30,
            Dock      = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleCenter,
            BackColor = Theme.Background,
            Margin    = new Padding(0, 4, 0, 0),
        };

        var tech = new DarkLabel
        {
            Text      = "WMI  ·  LIBREHARDWAREMONITOR  ·  PNP",
            Font      = Theme.FontCategory,
            ForeColor = Theme.TextMuted,
            AutoSize  = false,
            Height    = 20,
            Dock      = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleCenter,
            BackColor = Theme.Background,
            Margin    = new Padding(0, 0, 0, 34),
        };

        var start = new NeonButton
        {
            Text         = "Диагностика",
            Filled       = true,
            Accent       = Theme.AccentViolet,
            BackFill     = Theme.Background,
            CornerRadius = 12,
            Size         = new Size(320, 56),
            Font         = Theme.FontCta,
            Anchor       = AnchorStyles.None,
            Margin       = new Padding(0),
        };
        start.Click += async (_, _) => await RunDiagnosticsAsync();

        grid.Controls.Add(overline, 0, 1);
        grid.Controls.Add(title,    0, 2);
        grid.Controls.Add(subtitle, 0, 3);
        grid.Controls.Add(tech,     0, 4);
        grid.Controls.Add(start,    0, 5);

        _welcomeScreen.Controls.Add(grid);

        // ── Переключатель темы в правом верхнем углу приветствия ───────
        _themeToggle.Anchor          = AnchorStyles.Top | AnchorStyles.Right;
        _themeToggle.ToggleRequested += (_, _) => ToggleTheme();

        _welcomeScreen.Controls.Add(_themeToggle);
        _themeToggle.BringToFront();

        // ── Авторская гравировка в правом нижнем углу приветствия ─────
        _watermark.Text      = "DESIGN & DEV BY LEHASTOMATOLOG";
        _watermark.Font      = Theme.FontOf(8.2f);
        _watermark.BackColor = Theme.Background;
        _watermark.ForeColor = Theme.TextMuted;
        _watermark.Anchor    = AnchorStyles.Bottom | AnchorStyles.Right;

        _welcomeScreen.Controls.Add(_watermark);
        _watermark.BringToFront();

        // ── FAQ в левом нижнем углу, напротив авторской подписи ────────
        // Квадрат 44×44 и радиус 13 — как у переключателя темы:
        // обе служебные кнопки читаются как одна пара.
        _faqButton.Text         = "FAQ";
        _faqButton.Accent       = Theme.AccentViolet;
        _faqButton.BackFill     = Theme.Background;
        _faqButton.CornerRadius = 13;
        _faqButton.Size         = new Size(44, 44);
        _faqButton.Font         = Theme.FontOf(9.5f);
        _faqButton.Anchor       = AnchorStyles.Bottom | AnchorStyles.Left;
        _faqButton.Margin       = new Padding(0);
        _faqButton.Click       += (_, _) => OpenFaq();

        _welcomeScreen.Controls.Add(_faqButton);
        _faqButton.BringToFront();

        _welcomeScreen.Resize += (_, _) =>
        {
            PositionThemeToggle();
            PositionWatermark();
            PositionFaqButton();
        };

        PositionThemeToggle();
        PositionWatermark();
        PositionFaqButton();
    }

    /// <summary>FAQ прижат к левому нижнему углу на одной линии с подписью.</summary>
    private void PositionFaqButton()
    {
        _faqButton.Location = new Point(
            20,
            Math.Max(16, _welcomeScreen.ClientSize.Height - _faqButton.Height - 14));
    }

    /// <summary>
    /// Открывает справку. Перед показом снимаем копию приветствия:
    /// оверлей рисует её под затемнением, поэтому фон «просвечивает»
    /// вместе с заголовком, кнопкой и переключателем темы.
    /// </summary>
    private void OpenFaq()
    {
        _faq.Backdrop = CaptureWelcome();
        _faq.ShowModal();
    }

    /// <summary>
    /// Снимок приветственного экрана через PrintWindow: DrawToBitmap
    /// не отрисовывает кастомные контролы, лежащие поверх Dock=Fill сетки
    /// (переключатель темы, подпись, кнопку FAQ). PrintWindow печатает
    /// окно целиком, поэтому в кадр попадает всё, что видит пользователь.
    /// </summary>
    private Bitmap? CaptureWelcome()
    {
        var client = ClientSize;
        if (client.Width <= 0 || client.Height <= 0 || _welcomeScreen.Width <= 0)
            return null;

        try
        {
            using var full = new Bitmap(client.Width, client.Height);

            using (var g = Graphics.FromImage(full))
            {
                IntPtr hdc = g.GetHdc();

                try
                {
                    if (!PrintWindow(Handle, hdc, 2)) return null;
                }
                finally
                {
                    g.ReleaseHdc(hdc);
                }
            }

            // Приветствие занимает весь контент под шапкой приложения.
            var content = RectangleToScreen(ClientRectangle);
            var welcome = _welcomeScreen.RectangleToScreen(_welcomeScreen.ClientRectangle);

            var src = new Rectangle(
                welcome.X - content.X,
                welcome.Y - content.Y,
                welcome.Width,
                welcome.Height);

            src.Intersect(new Rectangle(Point.Empty, client));
            if (src.Width <= 0 || src.Height <= 0) return null;

            return full.Clone(src, full.PixelFormat);
        }
        catch
        {
            return null;   // без снимка справка просто ляжет на фон окна
        }
    }

    /// <summary>
    /// Прижимает подпись к правому нижнему углу приветствия. Anchor уже
    /// стоит на Bottom|Right, но размер текста зависит от шрифта и
    /// системного масштаба, поэтому ширину и позицию считаем сами.
    /// </summary>
    private void PositionWatermark()
    {
        var size = TextRenderer.MeasureText(_watermark.Text, _watermark.Font);

        _watermark.Size = new Size(size.Width + 2, size.Height);
        _watermark.Location = new Point(
            Math.Max(16, _welcomeScreen.ClientSize.Width  - _watermark.Width  - 22),
            Math.Max(16, _welcomeScreen.ClientSize.Height - _watermark.Height - 14));
    }

    private void PositionThemeToggle()
    {
        _themeToggle.Location = new Point(
            Math.Max(16, _welcomeScreen.ClientSize.Width - _themeToggle.Width - 24),
            24);
    }

    // ═══════════════════════════════════════════════════════════════════
    //  ТЕМА: мгновенное переключение палитры + перекраска контролов
    // ═══════════════════════════════════════════════════════════════════
    private void ToggleTheme()
    {
        Theme.SetLightTheme(!Theme.IsLightTheme);

        // Перекрашиваем всё дерево: цвета контролов хранятся значениями,
        // поэтому меняем их по ролям палитры, а не пересоздаём экраны.
        RecolorControl(this, header: false);

        // Иконка «солнце/полумесяц» плавно доигрывает переход.
        _themeToggle.SyncTheme();

        BackColor = Theme.Background;
        ForeColor = Theme.TextPrimary;

        Invalidate(true);
        Update();
    }

    /// <summary>
    /// Перекраска уже созданного дерева контролов. Особые типы обновляют
    /// свои цветовые свойства (Accent, BackFill, LineColor), остальные —
    /// BackColor/ForeColor через <see cref="Theme.Recolor"/>.
    /// </summary>
    private static void RecolorControl(Control control, bool header)
    {
        // Внутри шапки фон светлее фона окна: контекст важен, потому что
        // в тёмной теме Background и HeaderBackground совпадают.
        bool headerZone = header || (control is GamePanel gamePanel && gamePanel.DrawBottomLine);

        switch (control)
        {
            case Form form:
                form.BackColor = Theme.Background;
                form.ForeColor = Theme.TextPrimary;
                break;

            case GameCard card:
                card.BackColor = Theme.Background;
                card.Accent    = Theme.Recolor(card.Accent, headerZone);
                break;

            case GamePanel panel:
                panel.BackColor = headerZone
                    ? Theme.HeaderBackground
                    : Theme.Recolor(panel.BackColor, headerZone);
                panel.LineColor = Ui.Hairline;
                break;

            case NeonButton button:
                button.Accent = Theme.AccentViolet;

                if (button.BackFill is Color backFill)
                    button.BackFill = Theme.Recolor(backFill, headerZone);
                else
                    button.BackColor = Theme.Recolor(button.BackColor, headerZone);
                break;

            case ProgressStrip strip:
                strip.Accent    = Theme.AccentViolet;
                strip.BackColor = Theme.Recolor(strip.BackColor, headerZone);
                break;

            case WheelScrollBar wheel:
                wheel.Accent    = Theme.AccentViolet;
                wheel.BackColor = Theme.Background;
                break;

            case ResizeStrip strip:
                strip.BackColor   = strip.Edge == ResizeEdge.Top
                    ? Theme.HeaderBackground
                    : Theme.Background;
                strip.HeaderColor = Theme.HeaderBackground;
                strip.Invalidate();
                break;

            case ThemeToggleButton toggle:
                toggle.BackColor = Theme.Background;
                break;

            case TempGauge gauge:
                gauge.BackColor = Theme.Surface;
                gauge.Invalidate();
                break;

            default:
                control.BackColor = Theme.Recolor(control.BackColor, headerZone);
                break;
        }

        control.ForeColor = Theme.Recolor(control.ForeColor, headerZone);

        foreach (Control child in control.Controls)
            RecolorControl(child, headerZone);
    }

    // ═══════════════════════════════════════════════════════════════════
    //  ЭКРАН 2: СКАНИРОВАНИЕ
    // ═══════════════════════════════════════════════════════════════════
    private void BuildScanScreen()
    {
        _scanScreen.BackColor = Theme.Background;

        var root = new TableLayoutPanel
        {
            Dock        = DockStyle.Fill,
            ColumnCount = 1,
            RowCount    = 3,
            BackColor   = Theme.Background,
            Padding     = new Padding(40),
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 50f));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 50f));

        // Монолитная плитка в духе Bento Grid
        var card = new GameCard
        {
            SectionHeader = "СКАНИРОВАНИЕ СИСТЕМЫ",
            Accent        = Theme.AccentTeal,
            // +26px на внутренний буфер: видимая плитка остаётся 620×236.
            Size          = new Size(620 + GameCard.Glow * 2, 236 + GameCard.Glow * 2),
            Anchor        = AnchorStyles.None,
            Margin        = new Padding(0),
        };

        var body = new TableLayoutPanel
        {
            Dock        = DockStyle.Fill,
            ColumnCount = 1,
            RowCount    = 3,
            BackColor   = Theme.Surface,
            Margin      = new Padding(0),
            Padding     = new Padding(0),
        };
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        body.RowStyles.Add(new RowStyle(SizeType.Absolute, 34f));
        body.RowStyles.Add(new RowStyle(SizeType.Absolute, 14f));
        body.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        _scanStep.Text      = "Подготовка…";
        _scanStep.Font      = Theme.FontH2;
        _scanStep.ForeColor = Theme.TextPrimary;   // как названия в карточках
        _scanStep.Dock      = DockStyle.Fill;
        _scanStep.BackColor = Theme.Surface;
        _scanStep.Margin    = new Padding(0);

        _scanBar.Dock      = DockStyle.Fill;
        _scanBar.BackColor = Theme.Surface;
        _scanBar.Accent    = Theme.AccentViolet;
        _scanBar.Margin    = new Padding(0, 6, 0, 6);

        var hint = new DarkLabel
        {
            Text      = "WMI  ·  LHM  ·  PNP  ·  ДРАЙВЕРЫ",
            Font      = Theme.FontCategory,
            ForeColor = Theme.TextMuted,
            AutoSize  = false,
            Dock      = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleCenter,
            BackColor = Theme.Surface,
            Margin    = new Padding(0, 14, 0, 0),
        };

        body.Controls.Add(_scanStep, 0, 0);
        body.Controls.Add(_scanBar,  0, 1);
        body.Controls.Add(hint,      0, 2);

        card.Controls.Add(body);
        root.Controls.Add(card, 0, 1);

        _scanScreen.Controls.Add(root);
    }

    private void ScanStep(object? sender, EventArgs e)
    {
        _barPos += 6;
        if (_barPos > _scanBar.Width - 40) _barPos = 0;

        _scanBar.BarPosition = _barPos;
        _scanBar.Invalidate();

        // Три точки статуса: 0.09 рад за тик 16 мс ≈ один подскок в секунду.
        _scanStep.AdvanceDots(0.09f);
    }

    // ═══════════════════════════════════════════════════════════════════
    //  ЭКРАН 3: РЕЗУЛЬТАТЫ
    // ═══════════════════════════════════════════════════════════════════
    private void BuildResultScreen()
    {
        _resultScreen.BackColor = Theme.Background;

        var root = new TableLayoutPanel
        {
            Dock        = DockStyle.Fill,
            ColumnCount = 1,
            RowCount    = 2,
            BackColor   = Theme.Background,
            Margin      = new Padding(0),
            Padding     = new Padding(0),
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, ResultHeaderHeight));  // шапка
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));                 // список

        // ── Просторная шапка: тон в тон с окном, граница — hairline ──
        var header = new GamePanel
        {
            Dock           = DockStyle.Fill,
            BackColor      = Ui.HeaderBar,
            DrawBottomLine = true,
            LineColor      = Ui.Hairline,
            InnerPadding   = new Padding(30, 18, 18, 18),
            Margin         = new Padding(0),
        };

        var headerGrid = new TableLayoutPanel
        {
            Dock        = DockStyle.Fill,
            ColumnCount = 3,
            RowCount    = 1,
            BackColor   = Ui.HeaderBar,
            Margin      = new Padding(0),
        };
        headerGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        headerGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 141f)); // «На главную»
        headerGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 120f)); // «Заново»
        // Явная строка на всю высоту: кнопка центрируется по вертикали,
        // а не прилипает к нижней границе шапки.
        headerGrid.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        var titleStack = new TableLayoutPanel
        {
            ColumnCount    = 1,
            RowCount       = 2,
            AutoSize       = true,
            AutoSizeMode   = AutoSizeMode.GrowAndShrink,
            Anchor         = AnchorStyles.Left,
            BackColor      = Ui.HeaderBar,
            Margin         = new Padding(0),
        };
        titleStack.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        titleStack.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        titleStack.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var headLabel = new DarkLabel
        {
            Text      = "Расшифровка системы",
            Font      = Ui.FontHeader,
            ForeColor = Theme.TextPrimary,
            AutoSize  = true,
            BackColor = Ui.HeaderBar,
            Margin    = new Padding(0, 0, 0, 4),
        };

        _summary.Text      = "Готово к сканированию";
        _summary.Font      = Theme.FontDriver;
        _summary.ForeColor = Theme.TextMuted;
        _summary.AutoSize  = true;
        _summary.BackColor = Ui.HeaderBar;
        _summary.Margin    = new Padding(0);

        titleStack.Controls.Add(headLabel, 0, 0);
        titleStack.Controls.Add(_summary,  0, 1);

        var again = new NeonButton
        {
            Text         = "↻  Заново",
            Accent       = Theme.AccentViolet,
            BackFill     = Ui.HeaderBar,
            CornerRadius = 10,
            Size         = new Size(120, 38),
            Font         = Ui.FontButton,
            Anchor       = AnchorStyles.Right,
            Margin       = new Padding(0),
        };
        again.Click += async (_, _) => await RunDiagnosticsAsync();

        // Компактная ghost-кнопка возврата: тот же стиль, что у «Заново»,
        // но с отступом 9px слева от неё.
        var home = new NeonButton
        {
            Text         = "←  На главную",
            Accent       = Theme.AccentViolet,
            BackFill     = Ui.HeaderBar,
            CornerRadius = 10,
            Size         = new Size(132, 38),
            Font         = Ui.FontButton,
            Anchor       = AnchorStyles.Right,
            Margin       = new Padding(0, 0, 9, 0),
        };
        home.Click += (_, _) => ReturnToWelcome();

        headerGrid.Controls.Add(titleStack, 0, 0);
        headerGrid.Controls.Add(home,       1, 0);
        headerGrid.Controls.Add(again,      2, 0);
        header.Controls.Add(headerGrid);

        // ── Контейнер списка: вьюпорт + кастомный скроллбар-колесо ─────
        var listWrap = new GamePanel
        {
            Dock         = DockStyle.Fill,
            BackColor    = Theme.Background,
            // 4px + буфер карточки 18px = прежние 22px до первой плитки.
            InnerPadding = new Padding(0, 4, 0, 0),
            Margin       = new Padding(0),
        };

        var listRow = new TableLayoutPanel
        {
            Dock        = DockStyle.Fill,
            ColumnCount = 2,
            RowCount    = 1,
            BackColor   = Theme.Background,
            Margin      = new Padding(0),
        };
        listRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        listRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 24f)); // колесо
        listRow.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        // Вьюпорт: просто обрезает список, стандартный скроллбар не нужен.
        // Обычный Panel вместо DarkUI-панели: та заливает себя своим
        // тёмным цветом и не даёт прозрачности дойти до фона окна.
        _listClip.Dock        = DockStyle.Fill;
        _listClip.BackColor   = Theme.Background;
        _listClip.BorderStyle = BorderStyle.None;
        _listClip.Margin      = new Padding(0);

        // Автоскролл выключен: положением списка управляет колесо.
        // Список живёт без Dock и двигается по Y вручную (Top = -offset).
        _list.Dock          = DockStyle.None;
        _list.FlowDirection = FlowDirection.TopDown;
        _list.WrapContents  = false;
        _list.AutoScroll    = false;
        _list.AutoSize      = true;
        _list.AutoSizeMode  = AutoSizeMode.GrowAndShrink;
        // Отступы уменьшены на внутренний буфер карточки (Glow = 18px):
        // сама плитка рисуется с этим отступом, поэтому визуальные
        // поля остаются прежними — 30 слева, 18 справа и 30 снизу.
        // Сверху буфер не «отнять» отрицательным padding, поэтому
        // внешний верхний отступ компенсируется в listWrap.
        _list.Padding       = new Padding(12, 0, 0, 12);
        // Фон списка, вьюпорта, карточек и окна — один и тот же
        // Theme.Background (#0B0E14). Никакой прозрачности: свечение
        // карточки должно стыковаться с точно таким же цветом подложки.
        _list.BackColor     = Theme.Background;
        _list.BorderStyle   = BorderStyle.None;
        _list.Location      = new Point(0, 0);
        EnableDoubleBuffer(_list);
        EnableDoubleBuffer(_listClip);

        _list.SizeChanged += (_, _) => { ClampScroll(); SyncWheelBar(); };

        // Пока пользователь тянет границу окна, карточки не пересчитываются
        // на каждый пиксель: ширину и раскладку один раз обновит OnResizeEnd.
        // Иначе FlowLayoutPanel прокручивает layout десятки раз в секунду,
        // и каждая карточка перерисовывает свечение — интерфейс «плывёт».
        _listClip.ClientSizeChanged += (_, _) =>
        {
            if (_resizing) return;

            ResizeCards();
            ClampScroll();
            SyncWheelBar();
        };

        // Запасной путь: если фокус всё-таки на списке, WinForms пришлёт
        // MouseWheel сюда; Handled = true не даёт прокрутить дважды.
        _list.MouseWheel += (_, e) =>
        {
            HandleWheel(e.Delta);
            if (e is HandledMouseEventArgs h) h.Handled = true;
        };

        _wheelBar.Dock      = DockStyle.Fill;
        _wheelBar.Margin    = new Padding(0, 10, 0, 12);
        _wheelBar.Accent    = Theme.AccentViolet;
        _wheelBar.Scrolled += (_, _) => ScrollTo(_wheelBar.Value, animate: false);

        _scrollTimer.Tick += ScrollTick;

        _listClip.Controls.Add(_list);
        listRow.Controls.Add(_listClip, 0, 0);
        listRow.Controls.Add(_wheelBar, 1, 0);
        listWrap.Controls.Add(listRow);

        root.Controls.Add(header,   0, 0);
        root.Controls.Add(listWrap, 0, 1);
        _resultScreen.Controls.Add(root);
    }

    // ═══════════════════════════════════════════════════════════════════
    //  ПРОКРУТКА: колесо + плавное движение списка
    //
    //  Иллюзия вращения: фаза насечек считается из того же значения,
    //  что и смещение списка (см. WheelScrollBar.OnPaint), поэтому
    //  скорость «вращения» всегда 1:1 со скоростью прокрутки.
    // ═══════════════════════════════════════════════════════════════════

    private int MaxScroll => Math.Max(0, _list.Height - _listClip.ClientSize.Height);

    /// <summary>Курсор из lParam сообщения находится над областью прокрутки.</summary>
    private bool IsOverList(IntPtr lParam)
    {
        if (!_resultScreen.Visible || _listClip.IsDisposed) return false;

        long packed = (long)lParam;
        int sx = unchecked((short)(packed & 0xFFFF));
        int sy = unchecked((short)((packed >> 16) & 0xFFFF));

        var point = new Point(sx, sy);

        bool overList = _listClip.RectangleToScreen(_listClip.ClientRectangle).Contains(point);
        bool overWheel = _wheelBar.Visible
                      && _wheelBar.RectangleToScreen(_wheelBar.ClientRectangle).Contains(point);

        return overList || overWheel;
    }

    /// <summary>Обрабатывает колесо мыши: вниз — список вниз, вверх — вверх.</summary>
    private void HandleWheel(int delta)
    {
        if (delta == 0 || MaxScroll <= 0) return;

        // Одна «засечка» колеса = 120. Направление берём из знака дельты.
        int steps = delta / 120;
        if (steps == 0) steps = Math.Sign(delta);

        int lines = SystemInformation.MouseWheelScrollLines;
        int step = lines > 0
            ? lines * 48                                     // 3 строки по ~48 px
            : Math.Max(80, _listClip.ClientSize.Height * 9 / 10);

        ScrollBy(-steps * step);   // колесо вниз (delta < 0) — список вниз
    }

    private void ScrollBy(int pixels) => ScrollTo(_scrollTarget + pixels);

    /// <summary>Ставит цель прокрутки и запускает плавную доводку.</summary>
    private void ScrollTo(int offset, bool animate = true)
    {
        _scrollTarget = Math.Clamp(offset, 0, MaxScroll);

        if (!animate)
        {
            _scrollTimer.Stop();
            _scrollOffset = _scrollTarget;
            ApplyScroll();
            return;
        }

        if (!_scrollTimer.Enabled)
            _scrollTimer.Start();
    }

    /// <summary>Один кадр плавной доводки к целевой позиции.</summary>
    private void ScrollTick(object? sender, EventArgs e)
    {
        int diff = _scrollTarget - _scrollOffset;
        if (diff == 0)
        {
            _scrollTimer.Stop();
            return;
        }

        int step = (int)Math.Round(diff * 0.35);
        if (step == 0) step = Math.Sign(diff);

        _scrollOffset += step;
        ApplyScroll();
    }

    /// <summary>Применяет смещение к списку и к колесу.</summary>
    private void ApplyScroll()
    {
        _list.Top = -_scrollOffset;
        _wheelBar.SetValue(_scrollOffset);
        _wheelBar.Invalidate();

        // Прокрутка двигает карточки под неподвижным курсором: WinForms
        // не шлёт MouseEnter/MouseLeave, поэтому состояние уточняем вручную.
        bool inViewport = _listClip.ClientRectangle.Contains(
            _listClip.PointToClient(Cursor.Position));

        foreach (Control control in _list.Controls)
            if (control is GameCard card)
                card.RefreshHover(inViewport);
    }

    private void ClampScroll()
    {
        int max = MaxScroll;
        _scrollTarget = Math.Clamp(_scrollTarget, 0, max);
        if (_scrollOffset > max) _scrollOffset = max;
        ApplyScroll();
    }

    /// <summary>Передаёт колесу размер контента и долю видимой области.</summary>
    private void SyncWheelBar()
    {
        int content = _list.Height;
        int viewport = _listClip.ClientSize.Height;

        double ratio = content <= 0 ? 1.0 : (double)viewport / content;
        _wheelBar.Configure(MaxScroll, ratio, _scrollOffset);
    }

    // ═══════════════════════════════════════════════════════════════════
    //  КАРТОЧКА КОМПЛЕКТУЮЩЕГО  →  DarkSectionPanel
    //
    //  Заголовок панели считается категорией устройства. В правом
    //  верхнем углу — круглый виджет температуры (CPU/GPU), в правом
    //  нижнем — две компактные кнопки: «ДРАЙВЕРЫ» и «ИНФО».
    //  Название и драйвер идут между ними, в теле карточки.
    // ═══════════════════════════════════════════════════════════════════
    private Control BuildCard(HardwareItem item)
    {
        var accent = AccentFor(item.Category);

        // Высота включает буфер зума/ореола (по 18px сверху и снизу).
        // Шаг сетки — 192px: плитка 156px + два буфера по 18px. Соседние
        // карточки не пересекаются, поэтому их фоновые заливки не срезают
        // ореол друг друга. +4px к прежней высоте даёт воздух увеличенной
        // сфере температуры, чтобы она не упиралась в нижние кнопки.
        var card = new GameCard
        {
            Height        = 156 + GameCard.Glow * 2,
            Margin        = new Padding(0),
            Accent        = accent,
            SectionHeader = item.Category.ToUpperInvariant(),
        };

        // ── Виджет температуры: только у CPU/GPU, в правом верхнем углу ──
        // В название не входит, поэтому «ИНФО» ищет чистое имя модели.
        bool hasSensor = item.Category is "Процессор" or "Видеокарта";

        var gauge = new TempGauge
        {
            Caption = item.Category == "Процессор" ? "CPU" : "GPU",
            Size    = new Size(TempGauge.Diameter, TempGauge.Diameter),
            Margin  = new Padding(0),
        };

        if (hasSensor)
        {
            _tooltip.SetToolTip(gauge,
                item.Category == "Процессор"
                    ? "Температура процессора"
                    : "Температура видеокарты");
        }

        // ── Компактные ghost-кнопки: акцент только при наведении ──────
        var info = new NeonButton
        {
            Text         = "ИНФО",
            Accent       = Theme.AccentViolet,
            BackFill     = Theme.Surface,
            CornerRadius = 8,
            Size         = new Size(58, 26),
            Font         = Ui.FontButton,
            Margin       = new Padding(0),
        };
        info.Click += (_, _) => OpenWebSearch(item.Name);
        _tooltip.SetToolTip(info, $"Найти информацию: {item.Name}");

        var drivers = new NeonButton
        {
            Text         = "ДРАЙВЕРЫ",
            Accent       = Theme.AccentViolet,
            BackFill     = Theme.Surface,
            CornerRadius = 8,
            Size         = new Size(94, 26),
            Font         = Ui.FontButton,
            Margin       = new Padding(0),
        };
        drivers.Click += (_, _) => OpenDriverPage(item);
        _tooltip.SetToolTip(drivers, $"Официальные драйверы: {item.Name}");

        if (hasSensor)
        {
            if (!_tempGauges.TryGetValue(item.Category, out var gauges))
                _tempGauges[item.Category] = gauges = new List<TempGauge>();

            gauges.Add(gauge);
        }
        else
        {
            gauge.Visible = false;   // датчик температуры только у CPU/GPU
        }

        card.Controls.Add(gauge);
        card.Controls.Add(drivers);
        card.Controls.Add(info);

        // Ручная раскладка: виджет — в правом верхнем углу плитки,
        // кнопки — в правом нижнем, в один ряд. Координаты считаются
        // от плитки, а не от края контрола: между ними лежит буфер Glow.
        void PlaceCardItems()
        {
            int right  = card.ClientSize.Width - card.Inset - 22;
            int bottom = card.ClientSize.Height - card.Inset - 16;
            int top    = bottom - info.Height;

            info.Location    = new Point(right - info.Width, top);
            drivers.Location = new Point(info.Left - 8 - drivers.Width, top);
            gauge.Location   = new Point(right - gauge.Width, card.Inset + 2);
        }

        card.Resize += (_, _) => PlaceCardItems();

        // ── Тело карточки: название / драйвер / статус ─────────────────
        // Справа резервируем полосу под виджет температуры: круг свисает
        // из шапки в первый ряд, поэтому имя и драйвер заканчиваются
        // раньше, чем он начинается.
        var body = new TableLayoutPanel
        {
            Dock        = DockStyle.Fill,
            ColumnCount = 1,
            RowCount    = 3,
            BackColor   = Theme.Surface,
            Margin      = new Padding(0),
            Padding     = new Padding(0, 0, TempGauge.Diameter + 12, 0),
        };
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        body.RowStyles.Add(new RowStyle(SizeType.Absolute, 34f));
        body.RowStyles.Add(new RowStyle(SizeType.Absolute, 22f));
        body.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        var name = new DarkLabel
        {
            Text         = item.Name,
            Font         = Ui.FontCardName,
            ForeColor    = Theme.TextPrimary,
            AutoSize     = false,
            Dock         = DockStyle.Fill,
            AutoEllipsis = true,
            TextAlign    = ContentAlignment.MiddleLeft,
            BackColor    = Theme.Surface,
            Margin       = new Padding(0),
        };

        bool hasDriver = item.Driver is not ("—" or "");
        var driver = new DarkLabel
        {
            Text         = hasDriver ? $"Драйвер  {item.Driver}" : "Драйвер не определён",
            Font         = Theme.FontDriver,
            ForeColor    = hasDriver ? Theme.TextSecondary : Theme.TextMuted,
            AutoSize     = false,
            Dock         = DockStyle.Fill,
            AutoEllipsis = true,
            TextAlign    = ContentAlignment.MiddleLeft,
            BackColor    = Theme.Surface,
            Margin       = new Padding(0),
        };

        var date = item.DriverDate is "—" or "" ? "" : $"  ·  {item.DriverDate}";
        var statusText = item.Category switch
        {
            "Процессор" or "Видеокарта" or "Память" => "Активно",
            "Накопитель"                            => "Обнаружен",
            _                                       => "Подключено"
        };

        // Статус: маленькая цветная точка + приглушённый текст.
        // Справа оставляем полосу под кнопки «ДРАЙВЕРЫ»/«ИНФО»,
        // чтобы длинная дата не заезжала под них.
        int statusReserve = Math.Max(0,
            info.Width + 8 + drivers.Width - (TempGauge.Diameter + 12) + 8);

        var statusRow = new TableLayoutPanel
        {
            Dock        = DockStyle.Fill,
            ColumnCount = 2,
            RowCount    = 1,
            BackColor   = Theme.Surface,
            Margin      = new Padding(0),
            Padding     = new Padding(0, 0, statusReserve, 0),
        };
        statusRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 14f));
        statusRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        statusRow.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        var dot = new DarkLabel
        {
            Text      = "●",
            Font      = Theme.FontSmall,
            ForeColor = hasDriver ? Theme.Success : Theme.TextMuted,
            AutoSize  = false,
            Dock      = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft,
            BackColor = Theme.Surface,
            Margin    = new Padding(0),
        };

        var status = new DarkLabel
        {
            Text      = $"{statusText}{date}",
            Font      = Theme.FontDriver,
            ForeColor = Theme.TextMuted,
            AutoSize  = false,
            Dock      = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft,
            BackColor = Theme.Surface,
            Margin    = new Padding(0),
        };

        statusRow.Controls.Add(dot,    0, 0);
        statusRow.Controls.Add(status, 1, 0);

        body.Controls.Add(name,      0, 0);
        body.Controls.Add(driver,    0, 1);
        body.Controls.Add(statusRow, 0, 2);

        card.Controls.Add(body);

        // Тело добавлено последним, поэтому явно поднимаем виджет и
        // кнопки: круг свисает в первый ряд и должен быть поверх текста.
        gauge.BringToFront();
        info.BringToFront();
        drivers.BringToFront();

        PlaceCardItems();

        // Hover вешается после сборки — на карточку и всех её детей,
        // чтобы анимация не сбрасывалась над текстом и кнопками.
        card.HookHover();

        // Ширина задаётся централизованно в ResizeCards()
        return card;
    }

    /// <summary>Приглушённый категориальный акцент карточки.</summary>
    private static Color AccentFor(string category) => category switch
    {
        "Видеокарта" => Theme.AccentViolet,
        "Накопитель" => Theme.AccentSage,
        "Аудио"      => Theme.AccentRose,
        "Память"     => Theme.AccentIndigo,
        "Процессор"  => Theme.AccentTeal,
        _            => Theme.AccentGray
    };

    /// <summary>Открывает поиск по названию комплектующего в браузере.</summary>
    private static void OpenWebSearch(string query)
        => OpenUrl(Theme.BuildSearchUrl(query));

    /// <summary>
    /// Кнопка «ДРАЙВЕРЫ»: ведёт на официальную страницу производителя,
    /// если бренд известен, иначе — на точный поиск официального драйвера.
    /// </summary>
    private static void OpenDriverPage(HardwareItem item)
    {
        string url = OfficialDriverUrl(item.Name)
            ?? Theme.BuildSearchUrl($"{item.Name} official driver download");

        OpenUrl(url);
    }

    private static void OpenUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch
        {
            // Браузер не найден — приложение не падает
        }
    }

    // ─── Официальные страницы драйверов и фирменного ПО ─────────────────
    // Порядок важен: более конкретные бренды идут раньше коротких.
    private static readonly (string Brand, string Url)[] OfficialDriverSites =
    {
        ("NVIDIA",         "https://www.nvidia.com/Download/index.aspx"),
        ("GeForce",        "https://www.nvidia.com/Download/index.aspx"),
        ("AMD",            "https://www.amd.com/en/support"),
        ("Radeon",         "https://www.amd.com/en/support"),
        ("Ryzen",          "https://www.amd.com/en/support"),
        ("Intel",          "https://www.intel.com/content/www/us/en/download-center/home.html"),
        ("Realtek",        "https://www.realtek.com/en/downloads"),
        ("Logitech",       "https://www.logitechg.com/en-us/innovation/g-hub.html"),
        ("Ardor",          "https://ardor-gaming.com/drivers/"),
        ("Razer",          "https://www.razer.com/synapse-3"),
        ("HyperX",         "https://www.hyperx.com/pages/ngenuity"),
        ("SteelSeries",    "https://steelseries.com/gg"),
        ("Corsair",        "https://www.corsair.com/us/en/s/icue"),
        ("ASUS",           "https://www.asus.com/campaign/armoury-crate/"),
        ("ROG",            "https://www.asus.com/campaign/armoury-crate/"),
        ("MSI",            "https://www.msi.com/Landing/msi-center"),
        ("Gigabyte",       "https://www.gigabyte.com/Support/Utility"),
        ("AORUS",          "https://www.gigabyte.com/Support/Utility"),
        ("ASRock",         "https://www.asrock.com/support/index.asp"),
        ("Samsung",        "https://semiconductor.samsung.com/consumer-storage/magician/"),
        ("Kingston",       "https://www.kingston.com/en/support/technical/ssdmanager"),
        ("Fury",           "https://www.kingston.com/en/support/technical/ssdmanager"),
        ("Western Digital","https://support.wdc.com/downloads.aspx"),
        ("WD",             "https://support.wdc.com/downloads.aspx"),
        ("SanDisk",        "https://support.wdc.com/downloads.aspx"),
        ("Seagate",        "https://www.seagate.com/support/downloads/seatools/"),
        ("Crucial",        "https://www.crucial.com/support/storage-executive"),
        ("SK hynix",       "https://ssd.skhynix.com/"),
        ("Kioxia",         "https://www.kioxia.com/en-jp/business/ssd.html"),
        ("Creative",       "https://support.creative.com/"),
        ("A4Tech",         "https://bloody.com/en/downloads"),
        ("Bloody",         "https://bloody.com/en/downloads"),
        ("NZXT",           "https://nzxt.com/software/cam"),
        ("Thrustmaster",   "https://support.thrustmaster.com/"),
        ("8BitDo",         "https://www.8bitdo.com/"),
        ("DualSense",      "https://www.playstation.com/en-us/support/hardware/dualsense-wireless-controller/"),
        ("PlayStation",    "https://www.playstation.com/en-us/support/hardware/dualsense-wireless-controller/"),
        ("Sony",           "https://www.sony.com/electronics/support"),
        ("Xbox",           "https://support.xbox.com/help/hardware-network/controller/controller-drivers"),
        ("Acer",           "https://www.acer.com/us-en/support/product-support"),
        ("Predator",       "https://www.acer.com/us-en/support/product-support"),
        ("Dell",           "https://www.dell.com/support/home"),
        ("Alienware",      "https://www.dell.com/support/home"),
        ("HP",             "https://support.hp.com/us-en/drivers"),
        ("Lenovo",         "https://support.lenovo.com/us/en/downloads"),
        ("Legion",         "https://support.lenovo.com/us/en/downloads"),
        ("ThinkPad",       "https://support.lenovo.com/us/en/downloads"),
    };

    /// <summary>Ищет официальный сайт по бренду в названии модели.</summary>
    private static string? OfficialDriverUrl(string deviceName)
    {
        foreach (var (brand, url) in OfficialDriverSites)
        {
            if (ContainsBrand(deviceName, brand))
                return url;
        }

        return null;
    }

    /// <summary>
    /// Совпадение бренда по границе слова: «HP» не должно срабатывать
    /// внутри «HyperX», а «WD» — внутри «Western Digital».
    /// </summary>
    private static bool ContainsBrand(string name, string brand)
    {
        int from = 0;

        while (from <= name.Length - brand.Length)
        {
            int i = name.IndexOf(brand, from, StringComparison.OrdinalIgnoreCase);
            if (i < 0) return false;

            int end = i + brand.Length;

            bool leftOk  = i == 0 || !char.IsLetterOrDigit(name[i - 1]);
            bool rightOk = end == name.Length || !char.IsLetterOrDigit(name[end]);

            if (leftOk && rightOk) return true;

            from = i + 1;
        }

        return false;
    }

    // ═══════════════════════════════════════════════════════════════════
    //  ЛОГИКА
    // ═══════════════════════════════════════════════════════════════════
    private bool _busy;

    private async Task RunDiagnosticsAsync()
    {
        if (_busy) return;
        _busy = true;
        try
        {
            ShowScreen(_scanScreen);
            _scanStep.Text = "Инициализация…";
            StartScanAnimation();

            // WMI медленный — опрос в фоне, UI не блокируется
            var progress = new Progress<string>(s => _scanStep.Text = s);
            var items = await Task.Run(() => HardwareInfo.Collect(progress));

            StopScanAnimation();
            PopulateResults(items);
            ShowScreen(_resultScreen);

            // Возврат на приветствие останавливает таймер датчиков;
            // новый запуск диагностики должен снова его включить.
            _tempTimer.Start();

            // Первый замер сразу, не ожидая тика таймера
            await RefreshTemperaturesAsync();
        }
        finally
        {
            _busy = false;
        }
    }

    // ═══════════════════════════════════════════════════════════════════
    //  ТЕМПЕРАТУРЫ В РЕАЛЬНОМ ВРЕМЕНИ  (таймер 1 Гц)
    // ═══════════════════════════════════════════════════════════════════

    /// <summary>
    /// Тик таймера: читает ТОЛЬКО температуры и обновляет виджеты,
    /// не пересобирая карточки. Чтение идёт в фоне — обновление
    /// датчиков LHM не должно подвешивать UI.
    /// </summary>
    private async Task RefreshTemperaturesAsync()
    {
        if (_tempBusy || _tempGauges.Count == 0) return;

        _tempBusy = true;
        try
        {
            var snapshot = await Task.Run(HardwareInfo.ReadTemperatures);

            if (IsDisposed || Disposing) return;

            UpdateTemperature("Процессор",  snapshot.CpuCelsius);
            UpdateTemperature("Видеокарта", snapshot.GpuCelsius);

            _summary.Text = $"{_itemCount} компонентов  ·  CPU {FormatTemp(snapshot.CpuCelsius)}"
                          + $"  ·  GPU {FormatTemp(snapshot.GpuCelsius)}";
        }
        finally
        {
            _tempBusy = false;
        }
    }

    private static string FormatTemp(int? celsius) => celsius is null ? "н/д" : $"{celsius} °C";

    /// <summary>Передаёт свежее значение виджетам температуры.</summary>
    private void UpdateTemperature(string category, int? celsius)
    {
        if (!_tempGauges.TryGetValue(category, out var gauges)) return;

        foreach (var gauge in gauges)
        {
            if (gauge.IsDisposed) continue;

            gauge.SetValue(celsius);
        }
    }

    /// <summary>Esc закрывает справку, как обычное модальное окно.</summary>
    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (_faq.Visible && keyData == Keys.Escape)
        {
            _faq.BeginClose();
            return true;
        }

        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _tempTimer.Stop();
        _animTimer.Stop();
        _scrollTimer.Stop();
        HardwareInfo.ShutdownTemperatures();   // выгружаем ring0-драйвер LHM

        base.OnFormClosed(e);
    }

    private void StartScanAnimation()
    {
        _barPos = 0;
        _scanStep.ResetDots();
        _animTimer.Tick -= ScanStep;
        _animTimer.Tick += ScanStep;
        _animTimer.Start();
    }

    private void StopScanAnimation()
    {
        _animTimer.Tick -= ScanStep;
        _animTimer.Stop();
    }

    private void PopulateResults(List<HardwareItem> items)
    {
        _list.SuspendLayout();
        foreach (Control c in _list.Controls) c.Dispose();
        _list.Controls.Clear();
        _tempGauges.Clear();   // старые виджеты уничтожены вместе с карточками

        _itemCount = items.Count;
        _summary.Text = items.Count == 0
            ? "Нет данных"
            : $"{items.Count} компонентов  ·  ожидание датчиков…";

        if (items.Count == 0)
        {
            _list.Controls.Add(new DarkLabel
            {
                Text      = "Не удалось получить данные. Запустите приложение от имени администратора.",
                ForeColor = Theme.Error,
                AutoSize  = true,
                Font      = Theme.FontBody,
                Margin    = new Padding(0, 10, 0, 0),
            });
        }
        else
        {
            foreach (var item in items)
                _list.Controls.Add(BuildCard(item));
        }
        _list.ResumeLayout();

        // Ширина карточек считается по вьюпорту — он уже разложен.
        ResizeCards();

        // Новая выдача — начинаем список с самого верха.
        _scrollTarget = 0;
        _scrollOffset = 0;
        ApplyScroll();
        SyncWheelBar();
    }

    /// <summary>
    /// Подгоняет ширину карточек под ширину вьюпорта: системного
    /// скроллбара больше нет, справа от списка стоит своё «колесо».
    /// </summary>
    private void ResizeCards()
    {
        if (_list.Controls.Count == 0) return;

        // Ширина контрола включает буфер Glow с обеих сторон: плитка
        // должна остаться не уже 320px.
        int width = _listClip.ClientSize.Width - _list.Padding.Horizontal;
        if (width < 320 + GameCard.Glow * 2) return;   // слишком узко — не трогаем

        _list.SuspendLayout();
        foreach (Control c in _list.Controls)
        {
            c.Width = width;
            c.Invalidate();
        }
        _list.ResumeLayout();

        SyncWheelBar();
    }

    private void ShowScreen(GamePanel target)
    {
        _currentScreen = target;

        foreach (var p in new[] { _welcomeScreen, _scanScreen, _resultScreen })
            p.Visible = ReferenceEquals(p, target);

        // Видимость шапки результатов меняет высоту «шапочной» зоны,
        // которую должны повторять боковые полосы ресайза.
        LayoutResizeStrips();
    }

    /// <summary>
    /// Кнопка «На главную»: пока экран результатов скрыт, незачем каждую
    /// секунду читать датчики через ring0-драйвер. Таймер включится снова
    /// при следующем запуске диагностики.
    /// </summary>
    private void ReturnToWelcome()
    {
        _tempTimer.Stop();
        ShowScreen(_welcomeScreen);
    }

    /// <summary>Включает двойную буферизацию контейнера (FlowLayoutPanel).</summary>
    private static void EnableDoubleBuffer(Control control)
    {
        var prop = typeof(Control).GetProperty("DoubleBuffered",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        prop?.SetValue(control, true);
    }

    protected override void Dispose(bool disposing)
    {
        // Окно уже уничтожено — освобождаем HICON, извлечённые для WM_SETICON.
        base.Dispose(disposing);

        if (disposing)
        {
            foreach (var icon in _windowIcons)
                DestroyIcon(icon);

            _windowIcons.Clear();
        }
    }
}

// ═══════════════════════════════════════════════════════════════════════
//  ПРИМИТИВЫ ПОВЕРХ DarkUI: Bento-плитки, hairline, колесо
// ═══════════════════════════════════════════════════════════════════════

internal enum ResizeEdge { Left, Right, Top, Bottom }

/// <summary>
/// Невидимая 6px-полоса у края окна. Нужна потому, что контент занимает
/// всю клиентскую область и перекрывает форму: полоса ловит мышь у края
/// и через MainForm запускает WM_NCLBUTTONDOWN у top-level окна.
/// </summary>
internal sealed class ResizeStrip : Control
{
    private readonly MainForm _owner;

    public ResizeEdge Edge { get; }

    /// <summary>
    /// Высота верхней зоны, которую полоса должна покрасить как шапку.
    /// Полосы лежат поверх дочерних панелей, поэтому цвет берут не у
    /// родителя, а у того, что под ними: шапка приложения и шапка
    /// результатов в светлой теме светлее фона окна.
    /// </summary>
    public int HeaderHeight { get; set; }

    /// <summary>Цвет этой верхней зоны.</summary>
    public Color HeaderColor { get; set; } = Theme.HeaderBackground;

    public ResizeStrip(MainForm owner, ResizeEdge edge)
    {
        _owner = owner;
        Edge   = edge;

        SetStyle(ControlStyles.Selectable, false);
        TabStop     = false;
        DoubleBuffered = true;
        BackColor   = edge == ResizeEdge.Top ? Ui.HeaderBar : Theme.Background;
        Cursor      = edge is ResizeEdge.Left or ResizeEdge.Right
                    ? Cursors.SizeWE
                    : Cursors.SizeNS;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;

        // Основная часть полосы — цвет окна; верхняя зона — цвет шапки.
        g.Clear(BackColor);

        int band = Math.Min(HeaderHeight, Height);
        if (band <= 0) return;

        using (var brush = new SolidBrush(HeaderColor))
            g.FillRectangle(brush, 0, 0, Width, band);

        // Продолжаем hairline шапки до самого края окна: иначе в последних
        // 6px линии не хватает и угол выглядит обрезанным.
        if (band < Height)
        {
            using var pen = new Pen(Ui.Hairline, 1f);
            g.DrawLine(pen, 0, band - 1, Width, band - 1);
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);

        int hit = _owner.ResolveHitTest(PointToScreen(e.Location));
        Cursor = MainForm.CursorForHit(hit);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left)
        {
            // Классический старт ресайза borderless-окна: отпускаем захват
            // полосы и просим форму войти в системный цикл изменения размера.
            _owner.BeginChromeResize(PointToScreen(e.Location));
            return;
        }

        base.OnMouseDown(e);
    }
}

/// <summary>Палитра и шрифты, которых нет в Theme, но нужны новому UI.</summary>
internal static class Ui
{
    /// <summary>Шапки: в тёмной теме тон окна, в светлой — белее фона.</summary>
    public static Color HeaderBar => Theme.HeaderBackground;

    /// <summary>Фон трека прогресса — динамический, как и вся палитра.</summary>
    public static Color Track => Theme.IsLightTheme
        ? Color.FromArgb(0xC6, 0xCC, 0xD5)
        : Color.FromArgb(0x1C, 0x24, 0x30);

    /// <summary>Тонкая линия-разделитель между слоями интерфейса.</summary>
    public static Color Hairline => Theme.IsLightTheme
        ? Color.FromArgb(0xC3, 0xC9, 0xD2)
        : Color.FromArgb(0x1E, 0x26, 0x32);

    public static readonly Font FontBrand      = Theme.FontOf(12.5f, FontStyle.Bold);
    public static readonly Font FontCardName   = Theme.FontOf(11.5f, FontStyle.Bold);
    public static readonly Font FontCardHeader = Theme.FontOf(11.5f, FontStyle.Bold);
    public static readonly Font FontHeader     = Theme.FontOfDisplay(18f, FontStyle.Bold);
    public static readonly Font FontButton     = Theme.FontOf(10f);

    /// <summary>Скруглённый прямоугольник для Region/рамок.</summary>
    public static GraphicsPath Rounded(Rectangle bounds, int radius)
    {
        var path = new GraphicsPath();
        int d = Math.Min(radius * 2, Math.Min(bounds.Width, bounds.Height));

        if (d <= 2)
        {
            path.AddRectangle(bounds);
            return path;
        }

        path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
        path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
        path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
        path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    /// <summary>
    /// Рисует текст с небольшим межбуквенным интервалом — приём из HIG
    /// для маленьких uppercase-подписей (категории, overline).
    /// </summary>
    public static void DrawTrackedText(
        Graphics g, string text, Font font, Rectangle bounds, Color color, float tracking)
    {
        if (string.IsNullOrEmpty(text)) return;

        const TextFormatFlags flags = TextFormatFlags.NoPadding | TextFormatFlags.SingleLine;

        var glyphs = new string[text.Length];
        var widths = new int[text.Length];
        int total = 0;

        for (int i = 0; i < text.Length; i++)
        {
            glyphs[i] = text[i].ToString();
            widths[i] = TextRenderer.MeasureText(g, glyphs[i], font, Size.Empty, flags).Width;
            total += widths[i];
        }
        total += (int)Math.Round(tracking * Math.Max(0, text.Length - 1));

        // Не даём подписи вылезти за отведённую область.
        if (total > bounds.Width)
        {
            TextRenderer.DrawText(g, text, font, bounds, color,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter
              | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
            return;
        }

        int x = bounds.X;
        int y = bounds.Y + (bounds.Height - font.Height) / 2;

        for (int i = 0; i < glyphs.Length; i++)
        {
            TextRenderer.DrawText(g, glyphs[i], font, new Point(x, y), color, flags);
            x += widths[i] + (int)Math.Round(tracking);
        }
    }
}

/// <summary>
/// Плоская панель DarkSectionPanel: тот же базовый контрол библиотеки,
/// но без «рамки с заголовком» — для хостов экранов, шапок и списка.
/// </summary>
internal sealed class GamePanel : DarkSectionPanel
{
    public bool DrawBottomLine { get; set; }
    public Color LineColor { get; set; } = Ui.Hairline;

    /// <summary>Внутренние отступы (базовое свойство DarkSectionPanel только для чтения).</summary>
    public Padding InnerPadding
    {
        get => ((Panel)this).Padding;
        set => ((Panel)this).Padding = value;
    }

    public GamePanel()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint
               | ControlStyles.UserPaint
               | ControlStyles.OptimizedDoubleBuffer
               | ControlStyles.ResizeRedraw, true);

        ((Panel)this).Padding = new Padding(0);
        BackColor = Theme.Background;
        Font      = Theme.FontBody;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        // Clear вместо FillRectangle: иначе по краям панели остаётся
        // полупиксельный тёмный шов (особенность GDI+).
        e.Graphics.Clear(BackColor);

        if (!DrawBottomLine) return;

        // Одна спокойная hairline-линия вместо неонового свечения.
        using var pen = new Pen(LineColor, 1f);
        e.Graphics.DrawLine(pen, 0, Height - 1, Width, Height - 1);
    }
}

/// <summary>
/// Монолитная плитка комплектующего в стиле Bento Grid.
///
/// Никаких цветных полос и «шапок-плашек»: одна матовая поверхность,
/// мягкое скругление, hairline-рамка и маленькая точка категории.
/// Иерархию задаёт типографика, а не декор.
/// </summary>
internal sealed class GameCard : Panel
{
    /// <summary>
    /// Внутренний буфер контрола под зум и свечение (по 18px с каждой
    /// стороны). 18px хватает для яркого ореола радиусом 15px и 3px
    /// гарантированного зазора до края ClientRectangle.
    /// </summary>
    public const int Glow = 18;

    private const int Radius = 12;
    private const int SidePadding = 22;

    /// <summary>Насколько плитка подрастает в каждую сторону при наведении.</summary>
    private const float Grow = 2f;

    /// <summary>Шаг анимации за тик 15 мс: полный переход ≈ 105 мс.</summary>
    private const float Step = 0.16f;

    /// <summary>
    /// Насыщенность ореола у самой плитки (доля пути от фона к акценту)
    /// и гарантированный зазор между внешней границей свечения и краем
    /// ClientRectangle. Ореол — векторные кольца с плавным затуханием:
    /// самый внешний шаг имеет коэффициент 0, то есть цвет строго равен
    /// Theme.Background, поэтому прямоугольной ступеньки (ни у края
    /// контрола, ни вокруг свечения) не возникает.
    /// </summary>
    private const int HaloAlpha  = 160;
    private const int HaloMargin = 3;

    private readonly System.Windows.Forms.Timer _hoverTimer = new() { Interval = 15 };

    private float _hover;          // текущий прогресс 0..1
    private int   _hoverTarget;    // 0 или 1
    private bool  _hoverHooked;

    public int HeaderHeight { get; } = 44;
    public string SectionHeader { get; set; } = string.Empty;
    public Color Accent { get; set; } = Theme.AccentTeal;

    /// <summary>Отступ плитки от края контрола — для раскладки содержимого.</summary>
    public int Inset => Glow;

    public GameCard()
    {
        // Контрол полностью непрозрачный: ни SupportsTransparentBackColor,
        // ни Color.Transparent. Смешивание альфы поверх FlowLayoutPanel в
        // WinForms всё равно даёт тёмную кромку, поэтому карточка сама
        // заливает ClientRectangle цветом Theme.Background, а ореол рисуется
        // непрозрачными векторными кольцами (Lerp к Theme.Background).
        // Двойная буферизация обязательна: каждый кадр анимации меняет и
        // плитку, и ореол.
        SetStyle(ControlStyles.AllPaintingInWmPaint
               | ControlStyles.UserPaint
               | ControlStyles.OptimizedDoubleBuffer
               | ControlStyles.ResizeRedraw, true);

        DoubleBuffered = true;

        // Буфер Glow добавлен к каждому краю: контент остаётся на месте,
        // а плитка может расти и отбрасывать свечение внутри контрола.
        Padding = new Padding(
            SidePadding + Glow,
            HeaderHeight + 12 + Glow,
            SidePadding + Glow,
            16 + Glow);

        // Собственный фон — ровно цвет окна (#0B0E14). Region не
        // используется: он обрезал бы свечение и зум, поэтому углы
        // скругляются GraphicsPath, а не границами контрола.
        BackColor   = Theme.Background;
        BorderStyle = BorderStyle.None;
        Font        = Ui.FontCardHeader;

        _hoverTimer.Tick += (_, _) => AnimateHover();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _hoverTimer.Dispose();

        base.Dispose(disposing);
    }

    /// <summary>
    /// Подключает hover ко всей карточке и её детям. Вызывается после
    /// сборки, чтобы анимация не сбрасывалась над текстом, виджетом и «ИНФО».
    /// </summary>
    public void HookHover()
    {
        if (_hoverHooked) return;
        _hoverHooked = true;

        MouseEnter += (_, _) => SetHover(true);
        MouseLeave += (_, _) => SyncHover();

        foreach (var child in Descendants(this))
        {
            child.MouseEnter += (_, _) => SetHover(true);
            child.MouseLeave += (_, _) => SyncHover();
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;

        // Векторный рендер: контуры сглаживаются, а интерполяция
        // изображений выключена — фон и ореол рисуются только сплошными
        // цветами, без растягивания и сэмплинга.
        g.SmoothingMode     = SmoothingMode.AntiAlias;
        g.InterpolationMode = InterpolationMode.NearestNeighbor;
        g.PixelOffsetMode   = PixelOffsetMode.None;

        // Контрол непрозрачный: весь ClientRectangle заливается ровно тем
        // же Theme.Background (#0B0E14), что у формы, списка и вьюпорта.
        g.Clear(Theme.Background);

        float hover = _hover;

        // 1. Плитка: в покое отступает на Glow от краёв, при наведении
        //    подрастает на Grow во все стороны — зум от центра.
        int inset = (int)Math.Round(Glow - Grow * hover);
        var tile = new Rectangle(
            inset, inset,
            Math.Max(1, Width  - inset * 2),
            Math.Max(1, Height - inset * 2));

        if (tile.Width <= Radius * 2 || tile.Height <= Radius * 2)
            return;

        // 2. Фиолетовый ореол строго ПОД плиткой — 15 векторных
        //    скруглённых прямоугольников по 1px, от внешнего контура к
        //    плите. Ни Bitmap, ни DrawImage, ни ColorMatrix: на кромке
        //    картинки GDI+ подмешивал чёрную «пустоту», и вокруг свечения
        //    проступала тонкая прямоугольная рамка.
        //    Каждый следующий слой на 1px меньше предыдущего и перекрывает
        //    его, поэтому видимым остаётся ровно 1px предыдущего цвета.
        //    Коэффициент — peak * (1 - d/reach)^1.5 * hover; на внешнем
        //    шаге d = reach, коэффициент 0 и цвет строго равен
        //    Theme.Background (#0B0E14) — границы свечения не видно.
        if (hover > 0.01f)
        {
            float reach = Glow - HaloMargin;       // 15px
            float peak  = HaloAlpha / 255f;

            for (int step = (int)reach; step >= 1; step--)
            {
                float k = peak * MathF.Pow(1f - step / reach, 1.5f) * hover;
                Color glow = Theme.Lerp(Theme.Background, Theme.AccentViolet, k);

                // Радиус растёт вместе с отступом: кольца концентричны.
                var ring = Rectangle.Inflate(tile, step, step);

                using var path  = Ui.Rounded(ring, Radius + step);
                using var brush = new SolidBrush(glow);
                g.FillPath(brush, path);
            }
        }

        // 3. Матовая поверхность: цвет не меняется — подсвечивается
        //    только контур, а не сама плашка.
        using (var path = Ui.Rounded(tile, Radius))
        using (var brush = new SolidBrush(Theme.Surface))
            g.FillPath(brush, path);

        // 4. Контур плавно загорается тем же фиолетовым, что и кнопки.
        Color border = Theme.Lerp(Theme.BorderSoft, Theme.AccentViolet, hover);

        using (var path = Ui.Rounded(tile, Radius))
        using (var pen = new Pen(border, 1f))
            g.DrawPath(pen, path);

        // Едва заметный блик по верхней кромке — «стекло». На светлой
        // поверхности белый блик не виден, поэтому там он стальной.
        Color shine = Theme.IsLightTheme
            ? Theme.Alpha(Theme.TextSecondary, 26)
            : Theme.Alpha(Color.White, 10);

        using (var highlight = new Pen(shine, 1f))
            g.DrawLine(highlight, tile.Left + Radius, tile.Top + 1, tile.Right - Radius, tile.Top + 1);

        // Точка категории: единственный цветной маркер в плитке
        float dotY = tile.Top + HeaderHeight / 2f - 2.5f;
        using (var dot = new SolidBrush(Theme.Alpha(Accent, 235)))
            g.FillEllipse(dot, tile.Left + SidePadding, dotY, 5f, 5f);

        // Заголовок категории: uppercase с трекингом, приглушённый.
        // Справа резервируем место под круглый виджет температуры,
        // чтобы текст категории не заезжал под него.
        var textRect = new Rectangle(
            tile.Left + SidePadding + 12, tile.Top,
            Math.Max(0, tile.Width - SidePadding - 12 - 124),
            HeaderHeight);

        Ui.DrawTrackedText(g, SectionHeader, Font, textRect, Theme.TextSecondary, 1.1f);
    }

    private void SetHover(bool on)
    {
        int target = on ? 1 : 0;
        if (_hoverTarget == target) return;

        _hoverTarget = target;

        if (!_hoverTimer.Enabled)
            _hoverTimer.Start();
    }

    /// <summary>
    /// MouseLeave приходит и при переходе на дочерний контрол, поэтому
    /// состояние уточняется по реальной позиции курсора внутри карточки.
    /// </summary>
    private void SyncHover() => SetHover(CursorOverCard());

    /// <summary>Уточняет hover после прокрутки/сдвига списка.</summary>
    public void RefreshHover(bool cursorInViewport)
        => SetHover(cursorInViewport && CursorOverCard());

    /// <summary>
    /// Курсор над видимой плиткой, а не над пустым буфером Glow:
    /// иначе hover срабатывал бы за 10px до карточки.
    /// </summary>
    private bool CursorOverCard()
    {
        int inset = Glow - 1;
        var bounds = Rectangle.Inflate(ClientRectangle, -inset, -inset);

        return bounds.Contains(PointToClient(Cursor.Position));
    }

    private void AnimateHover()
    {
        float diff = _hoverTarget - _hover;

        if (Math.Abs(diff) <= Step)
        {
            _hover = _hoverTarget;
            _hoverTimer.Stop();
        }
        else
        {
            _hover += Math.Sign(diff) * Step;
        }

        // Полный кадр: Invalidate без аргументов перерисовывает и плитку,
        // и весь буфер Glow. Родитель каждый раз перерисовывается под
        // контролом заново, поэтому следов от предыдущего кадра не остаётся.
        Invalidate();
    }

    private static IEnumerable<Control> Descendants(Control root)
    {
        foreach (Control child in root.Controls)
        {
            yield return child;

            foreach (var nested in Descendants(child))
                yield return nested;
        }
    }
}

/// <summary>
/// Круглый виджет температуры в духе дисплея NZXT Kraken Elite.
///
/// Объёмная стеклянная сфера: радиальный градиент со смещённым вверх-влево
/// фокусом, световой блик у верхней кромки и акцентный ободок. В тёмной
/// теме сфера почти чёрная (#1E2430 → #07090D), в светлой Silver —
/// серебристая (#F1F5F9 → #B8C1CC). Дуга прогресса идёт от 30 °C до 95 °C,
/// на её конце — светящаяся точка. Значение плавно доводится к цели
/// таймером 15 мс, поэтому секундные замеры не «прыгают».
/// </summary>
internal sealed class TempGauge : Control
{
    /// <summary>Сторона контрола: сфера 74px + запас под свечение.</summary>
    public const int Diameter = 90;

    private const float SphereMargin = 8f;
    private const float MinTemp   = 30f;
    private const float MaxTemp   = 95f;
    private const float StartAngle = 135f;   // разрыв кольца — снизу
    private const float SweepAngle = 270f;

    private static readonly Color DigitDark   = Color.FromArgb(0xF2, 0xF5, 0xFA);
    private static readonly Color DigitLight  = Color.FromArgb(0x0F, 0x17, 0x2A);
    private static readonly Color CaptionLight = Color.FromArgb(0x47, 0x55, 0x69);
    private static readonly Color EmptyDark   = Color.FromArgb(0x66, 0x70, 0x7E);
    private static readonly Color EmptyLight  = Color.FromArgb(0x64, 0x74, 0x8B);

    private static readonly Font  DigitFont   = Theme.FontOf(13.5f, FontStyle.Bold);
    private static readonly Font  CaptionFont = Theme.FontOf(6.8f, FontStyle.Bold);

    private readonly System.Windows.Forms.Timer _anim = new() { Interval = 15 };

    private float _current = MinTemp;   // отображаемое значение
    private float _target  = MinTemp;   // цель с датчика
    private bool  _hasValue;
    private string _caption = "CPU";

    /// <summary>Подпись под цифрой: CPU или GPU.</summary>
    public string Caption
    {
        get => _caption;
        set
        {
            _caption = value ?? string.Empty;
            Invalidate();
        }
    }

    public TempGauge()
    {
        // Opaque + UserPaint + двойная буферизация: контрол сам заливает
        // весь прямоугольник, мерцания при анимации нет.
        SetStyle(ControlStyles.AllPaintingInWmPaint
               | ControlStyles.UserPaint
               | ControlStyles.OptimizedDoubleBuffer
               | ControlStyles.ResizeRedraw
               | ControlStyles.Opaque, true);

        SetStyle(ControlStyles.Selectable, false);

        BackColor   = Theme.Surface;
        TabStop     = false;
        Size        = new Size(Diameter, Diameter);
        AccessibleName = "Температура";

        _anim.Tick += Animate;
    }

    /// <summary>
    /// Принимает новый замер. null — датчик недоступен: кольцо гаснет,
    /// по центру остаётся прочерк.
    /// </summary>
    public void SetValue(int? celsius)
    {
        if (celsius is null)
        {
            _hasValue = false;
            _target = _current = MinTemp;
            _anim.Stop();
            Invalidate();
            return;
        }

        _hasValue = true;
        _target   = Math.Clamp(celsius.Value, (int)MinTemp, (int)MaxTemp);

        if (!_anim.Enabled)
            _anim.Start();
    }

    private void Animate(object? sender, EventArgs e)
    {
        float diff = _target - _current;

        if (Math.Abs(diff) < 0.25f)
        {
            _current = _target;
            _anim.Stop();
        }
        else
        {
            _current += diff * 0.22f;
        }

        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;

        g.SmoothingMode     = SmoothingMode.AntiAlias;
        g.PixelOffsetMode   = PixelOffsetMode.HighQuality;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;

        // Углы контрола сливаются с поверхностью карточки.
        g.Clear(Theme.Surface);

        bool light = Theme.IsLightTheme;

        // В светлой Silver-теме — яркий голубой, в тёмной — фиолетовый.
        Color accent = light
            ? Color.FromArgb(0x00, 0x77, 0xCC)
            : Theme.AccentViolet;

        float t = _hasValue
            ? Math.Clamp((_current - MinTemp) / (MaxTemp - MinTemp), 0f, 1f)
            : 0f;

        var disc = new RectangleF(
            SphereMargin, SphereMargin,
            Width - SphereMargin * 2, Height - SphereMargin * 2);

        // ── Мягкое свечение вокруг сферы ─────────────────────────────
        for (int i = 3; i >= 1; i--)
        {
            int alpha = _hasValue ? 8 + (3 - i) * 8 : 4;
            var ring  = RectangleF.Inflate(disc, i * 1.1f, i * 1.1f);

            using var halo = new Pen(Theme.Alpha(accent, alpha * 3), 1.2f + i * 0.9f);
            g.DrawEllipse(halo, ring);
        }

        // ── Объёмная стеклянная сфера ────────────────────────────────
        // PathGradientBrush с фокусом выше и левее центра: верхняя левая
        // часть ловит свет, нижняя правая уходит в тень. FocusScales
        // расширяет светлое ядро, чтобы переход был мягким, а не точечным.
        using (var spherePath = new GraphicsPath())
        {
            spherePath.AddEllipse(disc);

            using var sphere = new PathGradientBrush(spherePath)
            {
                CenterColor    = light
                    ? Color.FromArgb(0xF1, 0xF5, 0xF9)
                    : Color.FromArgb(0x1E, 0x24, 0x30),
                SurroundColors = new[]
                {
                    light
                        ? Color.FromArgb(0xB8, 0xC1, 0xCC)
                        : Color.FromArgb(0x07, 0x09, 0x0D),
                },
                CenterPoint    = new PointF(
                    disc.Left + disc.Width  * 0.42f,
                    disc.Top  + disc.Height * 0.40f),
            };

            sphere.FocusScales = new PointF(0.38f, 0.34f);

            g.FillPath(sphere, spherePath);
        }

        // ── Световой блик у верхней кромки, внутри ободка ────────────
        var glossRect = RectangleF.Inflate(disc, -3f, -3f);

        using (var gloss = new Pen(
                   Color.FromArgb(light ? 92 : 30, 0xFF, 0xFF, 0xFF),
                   light ? 2.2f : 1.6f)
               {
                   StartCap = LineCap.Round,
                   EndCap   = LineCap.Round,
               })
        {
            g.DrawArc(gloss, glossRect, 196f, 78f);
        }

        // В светлой теме добавляем мягкое пятно блика в верхней левой
        // четверти — почти белая выпуклая линза.
        if (light)
        {
            var specRect = new RectangleF(
                disc.Left + disc.Width  * 0.13f,
                disc.Top  + disc.Height * 0.10f,
                disc.Width  * 0.48f,
                disc.Height * 0.34f);

            using var specPath = new GraphicsPath();
            specPath.AddEllipse(specRect);

            using var spec = new PathGradientBrush(specPath)
            {
                CenterColor    = Color.FromArgb(150, 0xFF, 0xFF, 0xFF),
                SurroundColors = new[] { Color.FromArgb(0, 0xFF, 0xFF, 0xFF) },
                CenterPoint    = new PointF(
                    specRect.Left + specRect.Width  * 0.42f,
                    specRect.Top  + specRect.Height * 0.42f),
            };

            g.FillPath(spec, specPath);
        }

        // ── Тонкий акцентный ободок поверх градиента ─────────────────
        using (var bezel = new Pen(
                   Theme.Alpha(accent, _hasValue ? 130 : 64), 1.3f))
        {
            g.DrawEllipse(bezel, disc);
        }

        // ── Трек и акцентная дуга прогресса ──────────────────────────
        var arc = RectangleF.Inflate(disc, -5.5f, -5.5f);

        // На светлой сфере тёмный трек выглядел бы грязно — там он
        // серебристо-серый, в тёмной теме — графитовый.
        Color trackColor = light
            ? Color.FromArgb(0xC3, 0xCC, 0xD8)
            : Color.FromArgb(0x24, 0x2A, 0x34);

        using (var track = new Pen(trackColor, 3.2f)
               {
                   StartCap = LineCap.Round,
                   EndCap   = LineCap.Round,
               })
        {
            g.DrawArc(track, arc, StartAngle, SweepAngle);
        }

        if (t > 0.001f)
        {
            using var glow = new Pen(Theme.Alpha(accent, light ? 55 : 70), 5.8f)
            {
                StartCap = LineCap.Round,
                EndCap   = LineCap.Round,
            };
            g.DrawArc(glow, arc, StartAngle, SweepAngle * t);

            using var pen = new Pen(accent, 3.2f)
            {
                StartCap = LineCap.Round,
                EndCap   = LineCap.Round,
            };
            g.DrawArc(pen, arc, StartAngle, SweepAngle * t);

            // Светящаяся точка на кончике дуги.
            double rad = (StartAngle + SweepAngle * t) * Math.PI / 180.0;
            float cx = arc.Left + arc.Width / 2f;
            float cy = arc.Top + arc.Height / 2f;
            float rx = arc.Width / 2f;
            float ry = arc.Height / 2f;

            float px = cx + (float)Math.Cos(rad) * rx;
            float py = cy + (float)Math.Sin(rad) * ry;

            using (var halo = new SolidBrush(Theme.Alpha(accent, light ? 55 : 70)))
                g.FillEllipse(halo, px - 5f, py - 5f, 10f, 10f);

            using (var dot = new SolidBrush(accent))
                g.FillEllipse(dot, px - 2.6f, py - 2.6f, 5.2f, 5.2f);

            using (var core = new SolidBrush(Color.FromArgb(0xEE, 0xF4, 0xFF)))
                g.FillEllipse(core, px - 1.1f, py - 1.1f, 2.2f, 2.2f);
        }

        // ── Типографика: блок строго по центру сферы ─────────────────
        // Высота цифры и подписи берётся из шрифтов, поэтому одинаковые
        // поля сверху и снизу сохраняются при любом размере контрола.
        string digit = _hasValue ? $"{Math.Round(_current)}°" : "—";

        int digitH   = DigitFont.Height;
        int captionH = CaptionFont.Height;

        // +2px — оптическая поправка: чернила глифов сидят чуть выше
        // центра строки (запас под выносные элементы), поэтому без неё
        // блок казался бы приподнятым над геометрическим центром сферы.
        int textTop  = (Height - digitH - captionH) / 2 + 2;

        var digitRect   = new Rectangle(0, textTop, Width, digitH);
        var captionRect = new Rectangle(0, textTop + digitH, Width, captionH);

        const TextFormatFlags centerText =
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter
          | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine;

        TextRenderer.DrawText(g, digit, DigitFont, digitRect,
            _hasValue
                ? (light ? DigitLight : DigitDark)
                : (light ? EmptyLight : EmptyDark),
            centerText);

        // В светлой теме — глубокий графитово-стальной, в тёмной —
        // приглушённый лавандовый в тон акценту.
        Color captionColor = !_hasValue
            ? (light ? EmptyLight : EmptyDark)
            : light
                ? CaptionLight
                : Theme.Lerp(Color.FromArgb(0x07, 0x09, 0x0D), accent, 0.62f);

        TextRenderer.DrawText(g, _caption, CaptionFont, captionRect,
            captionColor, centerText);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _anim.Dispose();

        base.Dispose(disposing);
    }
}

/// <summary>
/// Компактный переключатель темы «солнце / полумесяц» на стартовом экране.
///
/// Иконка полностью векторная: центральный диск, восемь лучей и
/// перекрывающий круг цвета подложки, который «вырезает» полумесяц.
/// При смене темы таймер 16 мс плавно меняет прогресс 0..1: лучи
/// сжимаются и слегка проворачиваются, а перекрывающий круг наползает
/// на диск. Сам переход палитры выполняет MainForm — мгновенно.
/// </summary>
internal sealed class ThemeToggleButton : Control
{
    private const float AnimStep = 0.09f;   // полный морфинг ≈ 180 мс

    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 16 };

    private float _progress;   // 0 — солнце (светлая), 1 — полумесяц (тёмная)
    private float _target;
    private bool  _hover;
    private bool  _down;

    /// <summary>Пользователь нажал кнопку — пора переключить тему.</summary>
    public event EventHandler? ToggleRequested;

    public ThemeToggleButton()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint
               | ControlStyles.UserPaint
               | ControlStyles.OptimizedDoubleBuffer
               | ControlStyles.ResizeRedraw, true);

        SetStyle(ControlStyles.Selectable, false);

        BackColor = Theme.Background;
        Cursor    = Cursors.Hand;
        TabStop   = false;
        Size      = new Size(44, 44);

        _progress = _target = Theme.IsLightTheme ? 0f : 1f;
        AccessibleName       = "Переключить тему";

        _timer.Tick += (_, _) => Animate();
        Click       += (_, _) => ToggleRequested?.Invoke(this, EventArgs.Empty);

        MouseEnter += (_, _) => { _hover = true;  Invalidate(); };
        MouseLeave += (_, _) => { _hover = false; _down = false; Invalidate(); };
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

    /// <summary>Запускает морфинг иконки к текущей теме.</summary>
    public void SyncTheme()
    {
        _target = Theme.IsLightTheme ? 0f : 1f;

        if (!_timer.Enabled)
            _timer.Start();

        Invalidate();
    }

    private void Animate()
    {
        float diff = _target - _progress;

        if (Math.Abs(diff) <= AnimStep)
        {
            _progress = _target;
            _timer.Stop();
        }
        else
        {
            _progress += Math.Sign(diff) * AnimStep;
        }

        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;

        // Фон родителя (стартовый экран) — под скруглением.
        g.Clear(BackColor);

        var bounds = new Rectangle(0, 0, Width - 1, Height - 1);
        using var frame = Ui.Rounded(bounds, 13);

        // Hover только подсвечивает рамку и иконку: заливка остаётся
        // матовой и неизменной. Полная акцентная заливка — на зажатии.
        Color hoverAccent = Theme.IsLightTheme
            ? Color.FromArgb(0x00, 0x77, 0xCC)
            : Theme.AccentViolet;

        Color fill   = Theme.Lerp(Theme.Surface, Theme.AccentViolet, 0.035f);
        Color border = Theme.Lerp(Theme.BorderButton, hoverAccent, _hover ? 1f : 0f);

        if (_down)
        {
            fill   = hoverAccent;
            border = hoverAccent;
        }

        using (var brush = new SolidBrush(fill))
            g.FillPath(brush, frame);

        float stroke = _hover || _down ? 1.5f : 1f;
        var strokeBounds = new Rectangle(1, 1, Width - 3, Height - 3);
        using (var strokeFrame = Ui.Rounded(strokeBounds, 12))
        using (var pen = new Pen(border, stroke))
            g.DrawPath(pen, strokeFrame);

        float cx = Width / 2f;
        float cy = Height / 2f;
        float moon = Math.Clamp(_progress, 0f, 1f);
        float sun  = 1f - moon;

        // На hover солнце/месяц горят акцентом, при нажатии — белым.
        var accent = _down
            ? Theme.TextOnAccent
            : (_hover ? hoverAccent : Theme.AccentViolet);

        // ── Лучи: при переходе к полумесяцу укорачиваются, гаснут и
        //    немного проворачиваются по часовой стрелке. ──────────────
        if (sun > 0.02f)
        {
            float rotation = moon * (MathF.PI / 180f) * 24f;
            int   alpha    = (int)MathF.Round(235f * sun);

            using var ray = new Pen(Theme.Alpha(accent, alpha), 1.8f)
            {
                StartCap = LineCap.Round,
                EndCap   = LineCap.Round
            };

            for (int i = 0; i < 8; i++)
            {
                double angle = i * Math.PI / 4.0 + rotation;
                float  r0    = 8.2f;
                float  r1    = r0 + 3.4f * sun;

                g.DrawLine(ray,
                    cx + (float)Math.Cos(angle) * r0,
                    cy + (float)Math.Sin(angle) * r0,
                    cx + (float)Math.Cos(angle) * r1,
                    cy + (float)Math.Sin(angle) * r1);
            }
        }

        // ── Диск солнца ──────────────────────────────────────────────
        const float discRadius = 5.6f;
        using (var disc = new SolidBrush(accent))
            g.FillEllipse(disc, cx - discRadius, cy - discRadius,
                discRadius * 2f, discRadius * 2f);

        // ── Перекрывающий круг: в покое (солнце) он далеко и не мешает,
        //    к полумесяцу наползает на диск. Клип по диску не даёт кругу
        //    стирать лучи и выходить за пределы иконки. ───────────────
        if (moon > 0.001f)
        {
            float offset = 4.6f + 7.4f * sun;
            float ox     = cx + 0.72f * offset;
            float oy     = cy - 0.69f * offset;

            var savedClip = g.Clip;
            using (var discPath = new GraphicsPath())
            {
                discPath.AddEllipse(cx - discRadius, cy - discRadius,
                    discRadius * 2f, discRadius * 2f);
                g.SetClip(discPath);
            }

            using (var cover = new SolidBrush(fill))
                g.FillEllipse(cover, ox - discRadius - 0.2f, oy - discRadius - 0.2f,
                    discRadius * 2f + 0.4f, discRadius * 2f + 0.4f);

            g.Clip = savedClip;
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _timer.Dispose();

        base.Dispose(disposing);
    }
}

/// <summary>
/// Статус сканирования: строка текста и три «живые» точки, которые
/// поочерёдно подпрыгивают по синусоиде. Своего таймера у контрола нет:
/// фазу двигает общий таймер анимации экрана сканирования, поэтому
/// анимация синхронна с бегущей полосой прогресса.
/// </summary>
internal sealed class ScanStatusLabel : Control
{
    /// <summary>Шаг между центрами точек, px.</summary>
    private const float DotGap = 5f;

    /// <summary>Расстояние от текста до первой точки.</summary>
    private const float DotLead = 8f;

    private const float DotRadius = 2f;

    /// <summary>Высота подскока точки, px.</summary>
    private const float DotLift = 4.5f;

    private float _phase;

    public ScanStatusLabel()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint
               | ControlStyles.UserPaint
               | ControlStyles.OptimizedDoubleBuffer
               | ControlStyles.ResizeRedraw
               | ControlStyles.SupportsTransparentBackColor, true);

        DoubleBuffered = true;
        BackColor      = Color.Transparent;
        ForeColor      = Theme.TextPrimary;
        Font           = Theme.FontH2;
    }

    /// <summary>Сдвигает фазу волны и просит перерисовку кадра.</summary>
    public void AdvanceDots(float delta)
    {
        _phase += delta;

        if (_phase > MathF.Tau)
            _phase -= MathF.Tau;

        Invalidate();
    }

    /// <summary>Сбрасывает фазу перед новым сканированием.</summary>
    public void ResetDots() => _phase = 0f;

    protected override void OnTextChanged(EventArgs e)
    {
        base.OnTextChanged(e);
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode     = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

        // Точки — часть декора: убираем «…» из пришедшей строки, чтобы
        // не рисовать вторую, статичную.
        string text = (Text ?? string.Empty).TrimEnd(' ', '.', '…');

        const TextFormatFlags flags =
            TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;

        Size textSize = TextRenderer.MeasureText(
            g, text, Font, new Size(10000, 100), flags);

        // Центрируем связку «текст + три точки» как одно целое.
        float dotsWidth = DotLead + DotGap * 2 + DotRadius * 2;
        float left      = (Width - textSize.Width - dotsWidth) / 2f;
        float top       = (Height - textSize.Height) / 2f;

        TextRenderer.DrawText(g, text, Font,
            new Point((int)MathF.Round(left), (int)MathF.Round(top)), ForeColor, flags);

        // Волна бежит слева направо: у каждой точки своя фаза.
        // Точки стоят на базовой линии текста и подпрыгивают ТОЛЬКО
        // вверх: модуль синуса не даёт им уйти ниже низа букв, а в покое
        // низ точки совпадает с базовой линией.
        // Базовую линию считаем по метрикам шрифта (GDI её не отдаёт):
        // высота строки минус выносной элемент вниз. GetCellAscent для
        // этого не годится — он не включает internal leading, из-за
        // чего точки уезжали вверх от базовой линии.
        float scale         = Font.SizeInPoints * g.DpiY / 72f / Font.FontFamily.GetEmHeight(Font.Style);
        float lineSpacingPx = scale * Font.FontFamily.GetLineSpacing(Font.Style);
        float descentPx     = scale * Font.FontFamily.GetCellDescent(Font.Style);
        float baseY         = top + lineSpacingPx - descentPx - DotRadius;

        using var brush = new SolidBrush(ForeColor);

        for (int i = 0; i < 3; i++)
        {
            float lift = -MathF.Abs(MathF.Sin(_phase + i * 0.9f)) * DotLift;
            float cx   = left + textSize.Width + DotLead + DotRadius + i * DotGap;

            g.FillEllipse(brush,
                cx - DotRadius, baseY - DotRadius + lift,
                DotRadius * 2, DotRadius * 2);
        }
    }
}

/// <summary>Тонкая полоса с мягким бегущим градиентом.</summary>
internal sealed class ProgressStrip : DarkSectionPanel
{
    public int BarPosition { get; set; }
    public Color Accent { get; set; } = Theme.AccentViolet;

    public ProgressStrip()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint
               | ControlStyles.UserPaint
               | ControlStyles.OptimizedDoubleBuffer
               | ControlStyles.ResizeRedraw, true);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;

        g.Clear(BackColor);

        if (Width <= 0 || Height <= 0) return;

        // Тонкий трек по центру — как индикатор в macOS.
        int trackHeight = 6;
        var trackRect = new Rectangle(0, (Height - trackHeight) / 2, Width, trackHeight);
        using var trackPath = Ui.Rounded(trackRect, trackHeight / 2);

        using (var trackBrush = new SolidBrush(Ui.Track))
            g.FillPath(trackBrush, trackPath);

        int barWidth = Math.Max(90, Math.Min(190, Width / 3));
        var barRect = new Rectangle(BarPosition, trackRect.Y, barWidth, trackHeight);

        // Мягкое «дыхание» акцента: прозрачно → цвет → прозрачно.
        var blend = new ColorBlend
        {
            Colors = new[]
            {
                Theme.Alpha(Accent, 0),
                Theme.Alpha(Accent, 190),
                Theme.Alpha(Accent, 0)
            },
            Positions = new[] { 0f, 0.5f, 1f }
        };

        var savedClip = g.Clip;
        g.SetClip(trackPath);

        using (var brush = new LinearGradientBrush(
                   barRect, Color.Transparent, Accent, LinearGradientMode.Horizontal))
        {
            brush.InterpolationColors = blend;
            g.FillRectangle(brush, barRect);
        }

        g.Clip = savedClip;
    }
}

/// <summary>
/// Кастомный вертикальный скроллбар-«колесо мыши».
///
/// Вместо картинки-спрайта колесо рисуется кодом на GDI+: внутри бегунка
/// идут горизонтальные насечки барабана, фаза которых пропорциональна
/// значению прокрутки. Прокрутка вниз увеличивает значение — насечки бегут
/// вниз, вверх — уменьшает, и они бегут вверх. Отдельного таймера у анимации
/// нет, поэтому «вращение» всегда синхронно со списком 1:1.
///
/// Если захочется заменить код спрайтом:
/// 1) положите PNG-полосу кадров в Project → Properties → Resources
///    (файл, например, WheelStrip.png: N кадров друг под другом);
/// 2) в OnPaint вместо цикла с насечками нарисуйте кадр:
///      int frame = (int)(phase / FrameStep) % Frames;
///      g.DrawImage(Properties.Resources.WheelStrip, destRect,
///          new Rectangle(0, frame * FrameHeight, stripWidth, FrameHeight),
///          GraphicsUnit.Pixel);
/// где phase — то же смещение прокрутки, что и ниже.
/// </summary>
internal sealed class WheelScrollBar : Control
{
    private const int MinThumb     = 72;   // длинный, элегантный бегунок
    private const int NotchSpacing = 5;    // тонкие насечки Digital Crown
    private const int ThumbWidth   = 8;

    private int    _max;                   // максимальное смещение списка
    private double _ratio = 1.0;           // видимая часть контента (0..1)
    private int    _value;                 // текущее смещение списка

    private bool _dragging;
    private bool _hover;
    private int  _dragStartY;
    private int  _dragStartValue;

    public Color Accent { get; set; } = Theme.AccentViolet;

    /// <summary>Пользователь покрутил колесо или потянул бегунок.</summary>
    public event EventHandler? Scrolled;

    public int Value => _value;

    private bool HasScroll => _max > 0 && _ratio < 0.999;

    public WheelScrollBar()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint
               | ControlStyles.UserPaint
               | ControlStyles.OptimizedDoubleBuffer
               | ControlStyles.ResizeRedraw, true);

        // Клик по колесу не должен забирать фокус у списка/кнопок.
        SetStyle(ControlStyles.Selectable, false);

        BackColor = Theme.Background;
        TabStop   = false;
    }

    /// <summary>Синхронизация с состоянием списка (без события Scrolled).</summary>
    public void Configure(int max, double thumbRatio, int value)
    {
        _max   = Math.Max(0, max);
        _ratio = Math.Clamp(thumbRatio, 0.03, 1.0);
        _value = Math.Clamp(value, 0, _max);
        Invalidate();
    }

    /// <summary>Значение от списка (программная прокрутка, без события).</summary>
    public void SetValue(int value)
    {
        int v = Math.Clamp(value, 0, _max);
        if (v == _value) return;

        _value = v;
        Invalidate();
    }

    private Rectangle Track => new(Width / 2 - 1, 10, 2, Math.Max(1, Height - 20));

    private Rectangle Thumb
    {
        get
        {
            var track = Track;

            int height = Math.Max(MinThumb, (int)(track.Height * _ratio));
            if (height > track.Height) height = track.Height;

            int travel = track.Height - height;
            int y = _max <= 0
                ? track.Top
                : track.Top + (int)Math.Round(travel * (double)_value / _max);

            return new Rectangle(
                Width / 2 - ThumbWidth / 2, y, ThumbWidth, Math.Max(1, height));
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;

        g.Clear(BackColor);

        if (!HasScroll) return;

        // Дорожка — тонкая полупрозрачная линия, а не «жёлоб».
        var track = Track;
        using (var trackPath = Ui.Rounded(track, 1))
        using (var trackBrush = new SolidBrush(Theme.Alpha(Theme.AccentGray, 30)))
            g.FillPath(trackBrush, trackPath);

        var thumb = Thumb;
        bool active = _hover || _dragging;

        using var wheel = Ui.Rounded(thumb, ThumbWidth / 2);

        // «Glass» и насечки: в светлой теме белое стекло невидимо, поэтому
        // бегунок тонируется стальным, а штрихи рисуются тёмно-стальными
        // и плотнее — так колесо хорошо читается на светлом фоне.
        bool light = Theme.IsLightTheme;

        Color glass = light ? Theme.TextSecondary : Color.White;

        using (var body = new LinearGradientBrush(
                   thumb,
                   Theme.Alpha(glass, active ? (light ? 58 : 34) : (light ? 44 : 18)),
                   Theme.Alpha(glass, light ? 20 : 6),
                   LinearGradientMode.Vertical))
        {
            g.FillPath(body, wheel);
        }

        // Насечки Digital Crown. Фаза = смещение списка 1:1:
        // вниз список → значение растёт → насечки бегут вниз, и наоборот.
        var savedClip = g.Clip;
        g.SetClip(wheel);

        Color notchColor = active
            ? Accent
            : (light ? Color.FromArgb(0x47, 0x55, 0x69) : Theme.TextSecondary);

        float phase = _value;

        // На светлом фоне насечки делаются плотнее и темнее: полупрозрачные
        // тёмно-стальные штрихи читаются, но не спорят с контуром.
        int baseAlpha = light ? 34 : 16;
        int amplitude = active
            ? (light ? 96 : 72)
            : (light ? 74 : 52);

        for (float y = thumb.Top - NotchSpacing + phase % NotchSpacing;
             y < thumb.Bottom + NotchSpacing;
             y += NotchSpacing)
        {
            float t = (y - thumb.Top) / Math.Max(1f, thumb.Height);
            int alpha = baseAlpha
                      + (int)(amplitude * Math.Sin(Math.PI * Math.Clamp(t, 0f, 1f)));

            using var notch = new Pen(Theme.Alpha(notchColor, alpha), 1f);
            g.DrawLine(notch, thumb.Left + 2f, y, thumb.Right - 2f, y);
        }

        g.Clip = savedClip;

        // Контур: нейтральный в покое, фиолетовый при взаимодействии.
        using var edge = new Pen(
            Theme.Alpha(active ? Accent : Theme.TextSecondary, active ? 155 : 55), 1f);
        g.DrawPath(edge, wheel);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (!HasScroll) return;

        var thumb = Thumb;

        if (thumb.Contains(e.Location))
        {
            _dragging       = true;
            _dragStartY     = e.Y;
            _dragStartValue = _value;
            Capture         = true;
            Cursor          = Cursors.SizeNS;
            Invalidate();
            return;
        }

        // Клик по дорожке — страница вверх/вниз
        int page = Math.Max(60, thumb.Height);
        SetFromUser(_value + (e.Y < thumb.Top ? -page : page));
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!_dragging) return;

        int travel = Track.Height - Thumb.Height;
        if (travel <= 0) return;

        int delta = e.Y - _dragStartY;
        SetFromUser(_dragStartValue + (int)Math.Round(delta * (double)_max / travel));
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);

        _dragging = false;
        Capture   = false;
        Cursor    = _hover ? Cursors.Hand : Cursors.Default;
        Invalidate();
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        base.OnMouseEnter(e);
        _hover = true;
        Invalidate();
        if (HasScroll) Cursor = Cursors.Hand;
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        _hover = false;
        Invalidate();
        if (!_dragging) Cursor = Cursors.Default;
    }

    private void SetFromUser(int value)
    {
        int v = Math.Clamp(value, 0, _max);
        if (v == _value) return;

        _value = v;
        Invalidate();
        Scrolled?.Invoke(this, EventArgs.Empty);
    }
}

/// <summary>
/// Авторская подпись-«гравировка» на стартовом экране.
///
/// Обычный <see cref="Label"/> выводит текст через GDI, который не умеет
/// альфу и делает буквы полностью непрозрачными. Здесь текст рисуется
/// GDI+ кистью с Alpha, поэтому подпись действительно полупрозрачная
/// и мягко ложится на фон текущей темы.
/// </summary>
internal sealed class WatermarkLabel : Control
{
    /// <summary>Плотность «травления»: 0 — невидимо, 255 — обычный текст.</summary>
    public int Alpha { get; set; } = 120;

    public WatermarkLabel()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint
               | ControlStyles.UserPaint
               | ControlStyles.OptimizedDoubleBuffer
               | ControlStyles.ResizeRedraw, true);

        SetStyle(ControlStyles.Selectable, false);

        TabStop   = false;
        AutoSize  = false;
        BackColor = Theme.Background;
        ForeColor = Theme.TextMuted;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;

        // Фон совпадает с приветственным экраном — отдельной подложки не видно.
        g.Clear(BackColor);
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;

        using var brush  = new SolidBrush(Theme.Alpha(ForeColor, Alpha));
        using var format = (StringFormat)StringFormat.GenericTypographic.Clone();
        format.FormatFlags |= StringFormatFlags.NoWrap | StringFormatFlags.NoClip;

        var size = g.MeasureString(Text, Font, int.MaxValue, format);

        g.DrawString(Text, Font, brush,
            new PointF(0f, (Height - size.Height) / 2f), format);
    }
}

/// <summary>
/// Модальная справка «О проекте». Оверлей занимает весь контент окна,
/// затемняет снимок приветственного экрана и рисует по центру карточку
/// в стиле текущей темы. Вся графика — GDI+: это позволяет плавно
/// проявлять и гасить не только подложку, но и текст с кнопкой.
/// </summary>
internal sealed class FaqOverlay : Control
{
    // ─── Текст справки ──────────────────────────────────────────────────
    private const string Overline     = "СПРАВКА  ·  FAQ";
    private const string Title        = "О проекте PC Diagnostics";
    private const string SectionStory = "История создания";
    private const string SectionFeat  = "Основные возможности";

    private const string Story =
        "Изначально приложение задумывалось как экспериментальный проект по разработке " +
        "современного UI/UX дизайна, но в процессе переросло в полноценную утилиту " +
        "для диагностики ПК.";

    private static readonly string[] Features =
    {
        "Точное определение физического железа (CPU, GPU, RAM, накопители), " +
        "аудиоустройств и периферии (мыши, клавиатуры, геймпады) с реальными названиями моделей.",

        "Мониторинг температур процессора и видеокарты в реальном времени (Live-телеметрия).",

        "Быстрый поиск характеристик и официальных драйверов в один клик — кнопки «ИНФО» и «ДРАЙВЕРЫ».",

        "Поддержка тёмной и светлой (Silver) тем с плавными векторными анимациями."
    };

    // ─── Анимация и геометрия ───────────────────────────────────────────
    private const float FadeStep = 0.14f;
    private const int   CardWidth = 680;
    private const int   CardPad   = 30;
    private const int   ButtonW   = 150;
    private const int   ButtonH   = 42;

    private static readonly StringFormat Wrap = new()
    {
        Alignment      = StringAlignment.Near,
        LineAlignment  = StringAlignment.Near,
        Trimming       = StringTrimming.None,
        FormatFlags    = StringFormatFlags.LineLimit,
    };

    private static readonly StringFormat Center = new()
    {
        Alignment     = StringAlignment.Center,
        LineAlignment = StringAlignment.Center,
    };

    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 16 };

    private readonly Font _fOverline = Theme.FontOf(8.5f, FontStyle.Bold);
    private readonly Font _fTitle    = Theme.FontOf(17f,  FontStyle.Bold);
    private readonly Font _fSection  = Theme.FontOf(10.5f, FontStyle.Bold);
    private readonly Font _fBody     = Theme.FontOf(9.8f);
    private readonly Font _fButton   = Theme.FontOf(10f);

    private Bitmap? _backdrop;
    private float   _progress;
    private bool    _closing;
    private bool    _pressed;
    private bool    _hoverButton;

    private Rectangle  _cardRect;
    private RectangleF _closeRect;

    /// <summary>Снимок экрана под справкой; владение переходит оверлею.</summary>
    public Bitmap? Backdrop
    {
        get => _backdrop;
        set
        {
            _backdrop?.Dispose();
            _backdrop = value;
        }
    }

    public FaqOverlay()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint
               | ControlStyles.UserPaint
               | ControlStyles.OptimizedDoubleBuffer
               | ControlStyles.ResizeRedraw, true);

        SetStyle(ControlStyles.Selectable, false);

        Dock      = DockStyle.Fill;
        BackColor = Theme.Background;
        TabStop   = false;
        Visible   = false;
        AccessibleName = "Справка о проекте";

        _timer.Tick += (_, _) => Animate();
    }

    // ═══════════════════════════════════════════════════════════════════
    //  ОТКРЫТИЕ / ЗАКРЫТИЕ
    // ═══════════════════════════════════════════════════════════════════

    /// <summary>Показывает справку с плавным проявлением.</summary>
    public void ShowModal()
    {
        _closing     = false;
        _progress    = 0f;
        _pressed     = false;
        _hoverButton = false;
        Cursor       = Cursors.Default;

        Visible = true;
        BringToFront();

        _timer.Start();
        Invalidate();
    }

    /// <summary>Плавно гасит справку и прячет оверлей.</summary>
    public void BeginClose()
    {
        if (!Visible || _closing) return;

        _closing     = true;
        _pressed     = false;
        _hoverButton = false;
        Cursor       = Cursors.Default;

        _timer.Start();
        Invalidate();
    }

    private void Animate()
    {
        if (_closing)
        {
            _progress -= FadeStep;

            if (_progress <= 0f)
            {
                _progress = 0f;
                _timer.Stop();
                Visible = false;
            }
        }
        else
        {
            _progress += FadeStep;

            if (_progress >= 1f)
            {
                _progress = 1f;
                _timer.Stop();
            }
        }

        Invalidate();
    }

    // ═══════════════════════════════════════════════════════════════════
    //  ОТРИСОВКА
    // ═══════════════════════════════════════════════════════════════════

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode     = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;

        // Ease-out: карточка появляется мягко, без рывка на старте.
        float t    = 1f - MathF.Pow(1f - Math.Clamp(_progress, 0f, 1f), 3f);
        int   fade = (int)MathF.Round(255f * t);

        // ── Фон: снимок приветствия + затемнение ─────────────────────
        if (_backdrop is { } shot)
            g.DrawImage(shot, new Rectangle(Point.Empty, Size));
        else
            g.Clear(Theme.Background);

        int dim = (int)MathF.Round((Theme.IsLightTheme ? 96f : 168f) * t);
        if (dim > 0)
        {
            using var veil = new SolidBrush(Color.FromArgb(dim, 0, 0, 0));
            g.FillRectangle(veil, ClientRectangle);
        }

        if (t < 0.01f) return;

        var layout = BuildLayout(g);
        _cardRect  = layout.Card;
        _closeRect = layout.Close;

        int dy = (int)MathF.Round((1f - t) * 18f);
        var card = layout.Card;
        card.Offset(0, dy);

        // ── Мягкая тень под карточкой ────────────────────────────────
        var shadowRect = new Rectangle(card.X - 7, card.Y + 9, card.Width + 14, card.Height);
        using (var shadowPath = Ui.Rounded(shadowRect, 26))
        using (var shadow = new SolidBrush(Color.FromArgb((int)(95f * t), 0, 0, 0)))
            g.FillPath(shadow, shadowPath);

        // ── Сама карточка ────────────────────────────────────────────
        using (var path = Ui.Rounded(card, 18))
        {
            using (var fill = new SolidBrush(Theme.Alpha(Theme.Surface, fade)))
                g.FillPath(fill, path);

            using var border = new Pen(Theme.Alpha(Theme.Border, fade), 1f);
            g.DrawPath(border, path);
        }

        float left  = card.X + CardPad;
        float width = card.Width - CardPad * 2f;
        float top   = card.Y;   // карточка уже смещена на dy

        // ── Шапка карточки ───────────────────────────────────────────
        DrawWrapped(g, Overline, _fOverline, Theme.AccentViolet, fade,
            left, top + layout.Overline, width);

        DrawWrapped(g, Title, _fTitle, Theme.TextPrimary, fade,
            left, top + layout.Title, width);

        using (var line = new Pen(Theme.Alpha(Theme.Border, (int)(200f * t)), 1f))
            g.DrawLine(line, left, top + layout.Separator,
                left + width, top + layout.Separator);

        // ── История создания ─────────────────────────────────────────
        DrawWrapped(g, SectionStory, _fSection, Theme.AccentViolet, fade,
            left, top + layout.StoryHead, width);

        DrawWrapped(g, Story, _fBody, Theme.TextSecondary, fade,
            left, top + layout.StoryBody, width);

        // ── Возможности ──────────────────────────────────────────────
        DrawWrapped(g, SectionFeat, _fSection, Theme.AccentViolet, fade,
            left, top + layout.FeatureHead, width);

        for (int i = 0; i < Features.Length; i++)
        {
            float bulletY = top + layout.BulletTop[i];

            // Акцентная точка вместо маркера списка.
            using (var dot = new SolidBrush(Theme.Alpha(Theme.AccentViolet, fade)))
                g.FillEllipse(dot, left + 2f, bulletY + 6f, 5f, 5f);

            DrawWrapped(g, Features[i], _fBody, Theme.TextSecondary, fade,
                left + 18f, bulletY, width - 18f);
        }

        // ── Кнопка «Понятно» ─────────────────────────────────────────
        var close = layout.Close;
        close.Offset(0, dy);

        Color buttonColor = Theme.AccentViolet;
        if (_pressed)
            buttonColor = Theme.Lerp(buttonColor, Color.Black, 0.16f);
        else if (_hoverButton)
            buttonColor = Theme.IsLightTheme
                ? Theme.Lerp(buttonColor, Color.Black, 0.10f)
                : Theme.Lerp(buttonColor, Color.White, 0.15f);

        using (var buttonPath = Ui.Rounded(Rectangle.Round(close), 10))
        using (var buttonFill = new SolidBrush(Theme.Alpha(buttonColor, fade)))
            g.FillPath(buttonFill, buttonPath);

        using (var label = new SolidBrush(Theme.Alpha(Theme.TextOnAccent, fade)))
            g.DrawString("Понятно", _fButton, label, close, Center);
    }

    // ═══════════════════════════════════════════════════════════════════
    //  РАСКЛАДКА
    // ═══════════════════════════════════════════════════════════════════

    private sealed class DialogLayout
    {
        public Rectangle  Card;
        public RectangleF Close;
        public float Overline, Title, Separator;
        public float StoryHead, StoryBody, FeatureHead;
        public readonly float[] BulletTop = new float[Features.Length];
    }

    /// <summary>
    /// Считает высоту содержимого и центрирует карточку. Высоты строк
    /// берутся у того же GDI+-формата, которым потом рисуем, поэтому
    /// текст не «съезжает» и не наезжает на соседние блоки.
    /// </summary>
    private DialogLayout BuildLayout(Graphics g)
    {
        int   cardW   = Math.Min(CardWidth, Math.Max(420, Width - 64));
        float content = cardW - CardPad * 2f;

        float storyH = Measure(g, Story, _fBody, content).Height;

        var bulletH = new float[Features.Length];
        for (int i = 0; i < Features.Length; i++)
            bulletH[i] = Measure(g, Features[i], _fBody, content - 18f).Height;

        float y = CardPad;

        float overline = y; y += _fOverline.GetHeight(g) + 9f;
        float title    = y; y += Measure(g, Title, _fTitle, content).Height + 13f;
        float sep      = y; y += 17f;
        float storyHead = y; y += _fSection.GetHeight(g) + 5f;
        float storyBody = y; y += storyH + 17f;
        float featHead  = y; y += _fSection.GetHeight(g) + 7f;

        var tops = new float[Features.Length];
        for (int i = 0; i < Features.Length; i++)
        {
            tops[i] = y;
            y += bulletH[i] + (i < Features.Length - 1 ? 9f : 0f);
        }

        float buttonTop = y + 22f;
        float cardH     = buttonTop + ButtonH + CardPad;

        // На маленьком окне карточка не должна вылезать за контент.
        cardH = Math.Min(cardH, Height - 40f);

        var card = new Rectangle(
            (Width - cardW) / 2,
            Math.Max(20, (int)((Height - cardH) / 2f)),
            cardW,
            (int)MathF.Ceiling(cardH));

        var layout = new DialogLayout
        {
            Card        = card,
            Overline    = overline,
            Title       = title,
            Separator   = sep,
            StoryHead   = storyHead,
            StoryBody   = storyBody,
            FeatureHead = featHead,
            Close = new RectangleF(
                card.X + (cardW - ButtonW) / 2f,
                card.Y + buttonTop,
                ButtonW,
                ButtonH),
        };

        tops.CopyTo(layout.BulletTop, 0);
        return layout;
    }

    private static SizeF Measure(Graphics g, string text, Font font, float width)
        => g.MeasureString(text, font, new SizeF(width, 10000f), Wrap);

    private static void DrawWrapped(
        Graphics g, string text, Font font, Color color, int alpha,
        float x, float y, float width)
    {
        using var brush = new SolidBrush(Theme.Alpha(color, alpha));
        g.DrawString(text, font, brush,
            new RectangleF(x, y, width, 4000f), Wrap);
    }

    // ═══════════════════════════════════════════════════════════════════
    //  МЫШЬ: «Понятно», клик по затемнению, курсор
    // ═══════════════════════════════════════════════════════════════════

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);

        bool hover = _progress >= 0.9f && _closeRect.Contains(e.Location);
        Cursor = hover ? Cursors.Hand : Cursors.Default;

        if (hover != _hoverButton)
        {
            _hoverButton = hover;
            Invalidate();
        }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left || _progress < 0.5f) return;

        if (_closeRect.Contains(e.Location))
        {
            _pressed = true;
            Invalidate();
        }
        else if (!_cardRect.Contains(e.Location))
        {
            BeginClose();   // клик по затемнённому фону тоже закрывает
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Left || !_pressed) return;

        _pressed = false;

        if (_closeRect.Contains(e.Location))
            BeginClose();
        else
            Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);

        _pressed     = false;
        _hoverButton = false;
        Cursor       = Cursors.Default;
        Invalidate();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _timer.Dispose();
            _backdrop?.Dispose();

            _fOverline.Dispose();
            _fTitle.Dispose();
            _fSection.Dispose();
            _fBody.Dispose();
            _fButton.Dispose();
        }

        base.Dispose(disposing);
    }
}
