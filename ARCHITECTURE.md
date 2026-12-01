# Архитектура PC Diagnostics

Документ фиксирует текущее устройство проекта, дизайн-систему и правила,
которые нельзя нарушать при доработках. При любых будущих правках этот
визуальный стиль и архитектура сохраняются.

## 1. Стек и структура проекта

| Файл | Ответственность |
|---|---|
| `Program.cs` | Точка входа: `ApplicationConfiguration.Initialize()` + `Application.Run(new MainForm())`. |
| `PcDiag.csproj` | `net10.0-windows`, WinForms, `Nullable`, `PerMonitorV2`; пакеты `DarkUI.Refit`, `System.Management`, `LibreHardwareMonitorLib`; single-file self-contained publish. |
| `app.manifest` | `requireAdministrator`: без UAC не загружается ring0-драйвер LHM и не читаются температуры CPU. |
| `Theme.cs` | Единая палитра Dark / Apple Silver, роли цветов, шрифты Bahnschrift с fallback, URL поиска, хелперы цвета. |
| `NeonButton.cs` | Кастомная кнопка на `Control`: матовая заливка, скругление, hover-анимация, векторные глифы окна. |
| `HardwareInfo.cs` | Сбор данных: WMI, CfgMgr32, реестр `Enum`, каталог Logitech G HUB, датчики LibreHardwareMonitor. |
| `DriverResolver.cs` | Нормализация версий драйверов (NVIDIA `31.0.15.5161 → 551.61`) и дат WMI. |
| `MainForm.cs` | Форма, три экрана, вся кастомная графика и внутренние контролы (`GamePanel`, `GameCard`, `TempGauge`, `WheelScrollBar`, `FaqOverlay`, `ResizeStrip`, `Ui`). |
| `README.md` | Пользовательская документация: что показывает приложение и как им пользоваться. |
| `ARCHITECTURE.md` | Этот файл: архитектура и правила разработки. |

## 2. Разделение ответственности

### UI-слой

- `MainForm : DarkForm` — единственная форма. Системный заголовок DarkUI
  отключён (`TitleBarStyle = None`), шапка, экраны и кнопки окна собственные.
- Три экрана живут одновременно в `_host` и переключаются видимостью:
  `_welcomeScreen`, `_scanScreen`, `_resultScreen`.
- Вся графика рисуется вручную в `OnPaint` через GDI+; стандартные
  `Button`, `Label`-оформление и системный скроллбар не используются.
- Внутренние контролы объявлены в конце `MainForm.cs`:
  - `GamePanel` — плоская панель на `DarkSectionPanel` для хостов и шапок;
  - `GameCard : Panel` — Bento-плитка с буфером `Glow = 18px`, ореолом и hover;
  - `TempGauge : Control` — объёмный виджет температуры 90×90;
  - `WheelScrollBar : Control` — скроллбар-«колесо»;
  - `ThemeToggleButton`, `ScanStatusLabel`, `ProgressStrip`, `WatermarkLabel`,
    `FaqOverlay`, `ResizeStrip` — служебные контролы;
  - `Ui` — палитра, шрифты и GDI+-примитивы (`Rounded`, `DrawTrackedText`).

### Слой сбора данных

- `HardwareInfo` — статический сервис без ссылок на UI. Наружу отдаёт
  `List<HardwareItem>` и `TemperatureSnapshot`.
- Каждый этап сбора изолирован (`Step`): падение одного WMI-класса не
  отменяет остальные категории.
- Источники данных:
  - WMI: `Win32_Processor`, `Win32_VideoController`, `Win32_PhysicalMemory`,
    `Win32_DiskDrive`, `Win32_SoundDevice`, `Win32_PnPEntity`,
    `Win32_PnPSignedDriver`;
  - CfgMgr32: `BusReportedDeviceDesc`, `FriendlyName`, `DeviceDesc`,
    `Manufacturer`, родитель устройства;
  - реестр: `HKLM\SYSTEM\CurrentControlSet\Enum\<InstanceID>`;
  - необязательный каталог Logitech G HUB (`%ProgramData%\LGHUB\depots`),
    только чтение;
  - LibreHardwareMonitor: температуры CPU (`Core Max` → `CPU Package` →
    `Core Average` → `Tctl/Tdie`) и GPU (`GPU Core`), Hot Spot не берётся.
- `Computer` LHM открывается один раз и живёт до закрытия приложения;
  чтение идёт в фоновой задаче, UI не блокируется.
- `DriverResolver` не знает о UI и вызывается только из `HardwareInfo`.

### Поток данных

```
MainForm.RunDiagnosticsAsync
  → Task.Run(HardwareInfo.Collect)        // WMI/реестр/LHM в фоне
  → PopulateResults(items)
  → BuildCard(item)                       // UI-карточки
  → ShowScreen(_resultScreen)
  → _tempTimer (1 Гц) → ReadTemperatures  // только виджеты, без пересборки
```

## 3. Дизайн-система

### Палитра и темы

- `Theme` хранит роли (`PaletteRole`) и две реализации: `Dark(role)` и
  `Light(role)`. Публичные свойства (`Background`, `Surface`, `AccentViolet`,
  `TextPrimary`, `Border` …) читают текущий флаг `Theme.IsLightTheme`.
- Тёмная тема — графит: фон `#0B0E14`, карточки `#161B22`, акцент `#8B7CF6`.
- Светлая «Apple Silver» — прохладное анодированное серебро: фон `#D2D6DC`,
  шапки/карточки `#E4E7EC`, текст `#0F172A`, акцент `#0284C7`.
- В светлой теме hover-акцент кнопок углубляется до `#0077CC`, чтобы
  читаться на серебре.
- `Theme.Recolor(color, header)` переводит уже созданные контролы из старой
  палитры в новую по роли; `MainForm.RecolorControl` обходит дерево.

### Типографика

- Основа — геометрический `Bahnschrift`; fallback `Segoe UI` → `Arial`
  проверяется по `InstalledFontCollection` при старте.
- Шрифты создаются только через `Theme.FontOf` / `Theme.FontOfDisplay`.
- Иерархия — размером и начертанием: заголовки Bold, служебные данные
  Regular и приглушённые. Отдельного «терминального» моноширинного шрифта нет.

### Bento-карточки

- `GameCard` — одна матовая поверхность `Theme.Surface`, скругление 12px,
  hairline-рамка, точка категории 5px и блик по верхней кромке.
- Внутри контрола есть буфер `Glow = 18px`: плитка рисуется с отступом,
  поэтому зум и свечение не обрезаются HWND и не перестраивают layout.
- Hover: плитка не меняет цвет, растёт на 2px, рамка плавно переходит к
  акценту, под ней появляется мягкий ореол.
- Ореол — **только векторный**: 15 скруглённых колец `GraphicsPath` по 1px,
  цвет каждого шага — `Theme.Lerp(Theme.Background, Theme.AccentViolet, k)`,
  где `k = (HaloAlpha/255) * (1 − d/reach)^1.5 * hover`. Внешний шаг имеет
  `k = 0`, поэтому границы свечения не видно. Никаких `Bitmap`/`ColorMatrix`.

### Кастомные кнопки

- `NeonButton : Control` не вызывает `base.OnPaint`, поэтому блики и
  градиенты DarkUI не попадают на поверхность.
- Порядок: `Graphics.Clear` цветом родителя (`BackFill`) → скруглённый путь
  `Ui.Rounded` → матовая заливка → контур → текст/векторный глиф по центру.
- Состояния:
  - **покой** — матовая заливка, рамка 1px `BorderButton`, текст
    `TextSecondary`;
  - **hover** — заливка не меняется, рамка утолщается до 1.5px и вместе с
    текстом/иконкой загорается акцентом;
  - **нажатие** — ghost-кнопка полностью заливается акцентом, текст и иконка
    становятся белыми; после `MouseUp` возврат к матовому.
- `Filled = true` — главная CTA: акцентная заливка, осветление на hover и
  затемнение при нажатии.
- Иконки окна (`ButtonGlyph`) рисуются вектором: `Minimize`, `Maximize`,
  `Restore` (два перекрывающихся квадратика), `Close`.

### Виджеты температуры

- `TempGauge` 90×90 (сфера 74px) в духе NZXT Kraken Elite.
- Сфера объёмная: `PathGradientBrush` со смещённым вверх-влево фокусом,
  световой блик у верхней кромки, акцентный ободок.
- Дуга прогресса 30–95 °C с светящейся точкой на конце; цифра и подпись
  `CPU`/`GPU` центрируются как единый блок.
- Внутренний таймер 15 мс плавно доводит значение, поэтому секундные замеры
  не «прыгают». Нет датчика — прочерк и приглушённый ободок.

### Скроллбар-«колесо»

- `WheelScrollBar` рисуется кодом: дорожка, «стеклянный» бегунок и насечки
  Digital Crown.
- Фаза насечек равна смещению списка 1:1: вниз — бегут вниз, вверх — вверх.
- Бегунок тянется мышью, клик по дорожке листает страницу, колесо мыши
  перехватывается в `WndProc` (`WM_MOUSEWHEEL`) над всей областью списка.

## 4. Безрамочное окно

- `CreateParams` вырезает `WS_CAPTION`, но **оставляет `WS_THICKFRAME`**:
  без него Windows не запускает ресайз по HT-кодам.
- `WS_EX_COMPOSITED` **не используется**: на части GPU/разрешений он
  блокировал перерисовку расширенной области при максимизации. Плавность
  обеспечивают `DoubleBuffered = true` формы и карточек.
- `WndProc`:
  - `WM_NCCALCSIZE` при `wParam != 0` возвращает `0` — non-client area нет;
  - `WM_NCPAINT` / `WM_NCACTIVATE` возвращают `1` — ОС не рисует рамку;
  - `WM_NCUAHDRAWCAPTION` / `WM_NCUAHDRAWFRAME` гасятся — UxTheme не рисует
    themed-шапку мимо `WM_NCPAINT`;
  - `WM_NCHITTEST` определяет 6px зоны ресайза, `HTCAPTION` для шапки и
    `HTCLIENT` для кнопок окна;
  - `WM_NCLBUTTONDBLCLK` по шапке переключает Maximize/Restore;
  - `WM_MOUSEWHEEL` крутит список.
- Поверх контента лежат четыре `ResizeStrip` — они принимают мышь у края и
  запускают системный ресайз через `ReleaseCapture` + `WM_NCLBUTTONDOWN`.
- Скругление окна — нативное `DwmSetWindowAttribute`
  (`DWMWA_WINDOW_CORNER_PREFERENCE = 33`, `DWMWCP_ROUND = 2`) на Windows 11.
- Кнопки окна: «свернуть» (`-`), «развернуть/восстановить» (`□` / два
  квадратика) и «закрыть» (`X`) — одинаковые `NeonButton` 34×28, радиус 8px.
  Двойной клик по шапке делает то же, что кнопка разворота.
- При развороте выставляется `MaximizedBounds = Screen.FromHandle(Handle).WorkingArea`,
  чтобы окно не перекрывало панель задач и не выходило за монитор.
- `OnSizeChanged` принудительно пересчитывает шапку, кнопки, `_list`,
  ширину карточек и скроллбар, затем вызывает `PerformLayout()`,
  `Invalidate(true)` и `Update()` — правая и нижняя области не остаются
  непрорисованными до наведения курсора. Во время интерактивного ресайза
  (`_resizing`) тяжёлая раскладка откладывается до `OnResizeEnd`, чтобы
  сохранить плавность перетаскивания.
- `app.manifest` требует права администратора: LHM читает CPU-датчики через
  ring0-драйвер. Запуск без elevation оставляет температуры `null`.

## 5. Правила будущих правок

1. Сохранять визуальный язык: Bento-плитки, скругления, hairline-рамки,
   матовые поверхности, сдержанные акценты и типографику Bahnschrift.
2. Не заменять ручную GDI+-отрисовку стандартными WinForms-контролами и не
   добавлять неон, градиентные заливки и цветные полосы.
3. Новые цвета и шрифты добавлять только через роли `Theme` / `Ui`, чтобы
   обе темы оставались согласованными.
4. Свечение карточек оставлять векторным (`GraphicsPath`), без растра.
5. Сбор данных держать отдельно от UI: `HardwareInfo` не должен ссылаться
   на контролы, а `MainForm` — на WMI напрямую.
6. Не включать обратно `WS_EX_COMPOSITED` и не ломать связку
   `WM_NCCALCSIZE` / `WM_NCHITTEST` / `ResizeStrip`.
7. Любая новая кнопка окна или шапки должна использовать `NeonButton`
   с тем же размером, радиусом и состояниями Hover/Click.
8. После изменений собирать проект и обновлять автономный релиз:
   `dotnet publish -c Release -r win-x64 --self-contained true -o ./Release_Final`.
