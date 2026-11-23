using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using LibreHardwareMonitor.Hardware;
using Microsoft.Win32;

namespace PcDiag;

/// <summary>Одна строка результата: устройство, драйвер, дата, иконка.</summary>
public record HardwareItem(
    string Category,       // "Видеокарта" / "Клавиатура"
    string Name,           // "NVIDIA GeForce RTX 4060" / "Akko Keyboard"
    string Driver,         // "551.61" / "Подключено"
    string DriverDate,     // "12.03.2024" / "—"
    string Icon);          // emoji-иконка категории

/// <summary>
/// Сбор данных о физическом железе и реально подключённой периферии.
///
/// Железо:    Win32_Processor, Win32_VideoController,
///            Win32_PhysicalMemory, Win32_DiskDrive
/// Периферия: Win32_PnPEntity (классы Keyboard/Mouse/HIDClass/XboxComposite).
///            Имя модели берётся не из Win32_Keyboard, а из PnP-свойств
///            BusReportedDeviceDesc / FriendlyName (CfgMgr32) — это те же
///            названия, что видит пользователь в Диспетчере устройств.
///
/// Составное USB-устройство (ресивер мыши, клавиатура с мультимедиа,
/// гарнитура с кнопками) даёт несколько HID-узлов, поэтому все они
/// группируются по физическому USB-корню и дают РОВНО ОДНУ строку.
/// </summary>
public static class HardwareInfo
{
    public static List<HardwareItem> Collect(IProgress<string>? progress = null)
    {
        // Кэши живут в пределах одного сканирования
        _driverById.Clear();
        _driverNameById.Clear();
        _loadedClasses.Clear();
        _propCache.Clear();
        _devCache.Clear();
        _regCache.Clear();
        _pnpAll.Clear();
        _pnpCaption.Clear();

        var list = new List<HardwareItem>();

        // Датчики LHM открываются параллельно с опросом WMI: установка
        // драйвера занимает ~2 с, и это время не тратится впустую.
        WarmUpTemperatures();

        // Каждый этап изолирован: сбой одного WMI-класса не отменяет
        // остальные категории и не оставляет UI на экране сканирования.
        Step("Опрос процессора…",                progress, AddCpu,              list);
        Step("Опрос видеокарты…",                progress, AddGpu,              list);
        Step("Сканирование оперативной памяти…", progress, AddRam,              list);
        Step("Опрос накопителей…",               progress, AddDisks,            list);
        Step("Поиск аудиоустройств…",             progress, AddSoundDevices,     list);
        Step("Поиск клавиатур и мышей…",         progress, AddInputDevices,     list);
        Step("Поиск геймпадов…",                 progress, AddGamepads,         list);

        return list;
    }

    /// <summary>Выполняет этап сбора, глотая ошибки конкретного WMI-класса.</summary>
    private static void Step(string message, IProgress<string>? progress,
                             Action<List<HardwareItem>> collect, List<HardwareItem> list)
    {
        progress?.Report(message);
        try { collect(list); }
        catch { /* категория недоступна — остальные данные сохраняем */ }
    }

    // ═══════════════════════════════════════════════════════════════
    //  БАЗОВЫЕ ХЕЛПЕРЫ WMI
    // ═══════════════════════════════════════════════════════════════

    /// <summary>Безопасный WMI-запрос: недоступный класс не роняет приложение.</summary>
    private static IEnumerable<ManagementObject> Query(string wmiClass, string? condition = null)
    {
        var scope = new ManagementScope(@"\\.\root\CIMV2");
        var q = $"SELECT * FROM {wmiClass}" + (condition is null ? "" : $" WHERE {condition}");

        // Результат материализуется внутри try: ManagementObjectCollection
        // ленивая, и отсутствующий класс (Win32_JoystickController) кидает
        // "Недопустимый класс" не в Get(), а при первом MoveNext().
        var found = new List<ManagementObject>();
        try
        {
            using var searcher = new ManagementObjectSearcher(scope, new ObjectQuery(q));
            foreach (ManagementObject o in searcher.Get()) found.Add(o);
        }
        catch
        {
            yield break; // WMI-класс отсутствует — молча пропускаем
        }

        foreach (var o in found) yield return o;
    }

    private static string Str(ManagementObject o, string prop)
    {
        try { return o[prop]?.ToString()?.Trim() ?? ""; }
        catch { return ""; }
    }

    private static string FirstNonEmpty(params string[] values)
        => values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v)) ?? "";

    /// <summary>Понятное имя устройства: Name → Description → Caption.</summary>
    private static string PickName(ManagementObject o)
        => FirstNonEmpty(Str(o, "Name"), Str(o, "Description"), Str(o, "Caption"))
           .Replace("  ", " ")
           .Trim();

    // ═══════════════════════════════════════════════════════════════
    //  ДРАЙВЕРЫ: DeviceID → версия + дата
    //  Строится один раз и только по нужным классам устройств.
    // ═══════════════════════════════════════════════════════════════
    private static readonly Dictionary<string, (string Version, string Date)> _driverById
        = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>DeviceID → имя из драйвера (DeviceName/Description).</summary>
    private static readonly Dictionary<string, string> _driverNameById
        = new(StringComparer.OrdinalIgnoreCase);

    private static readonly HashSet<string> _loadedClasses
        = new(StringComparer.OrdinalIgnoreCase);

    private static void EnsureDriverClasses(params string[] deviceClasses)
    {
        foreach (var cls in deviceClasses)
        {
            if (!_loadedClasses.Add(cls)) continue;

            foreach (var o in Query("Win32_PnPSignedDriver", $"DeviceClass='{cls}'"))
            {
                var version = Str(o, "DriverVersion");
                var id      = Str(o, "DeviceID");
                if (string.IsNullOrWhiteSpace(version) || string.IsNullOrEmpty(id)) continue;

                _driverById[id] = (version, DriverResolver.PrettyDate(Str(o, "DriverDate")));

                // DeviceName/Description — коммерческое имя из INF-файла драйвера
                var display = FirstNonEmpty(Str(o, "DeviceName"), Str(o, "Description"));
                if (display.Length > 0) _driverNameById[id] = display;
            }
        }
    }

    /// <summary>Версия драйвера строго по DeviceID. null — версия не найдена.</summary>
    private static (string? Version, string Date) LookupDriver(string deviceId)
    {
        if (deviceId.Length > 0 && _driverById.TryGetValue(deviceId, out var hit))
            return (hit.Version, hit.Date);
        return (null, "—");
    }

    /// <summary>Имя устройства из драйвера (DeviceName / Description).</summary>
    private static string DriverDisplayName(string deviceId)
        => deviceId.Length > 0 && _driverNameById.TryGetValue(deviceId, out var name) ? name : "";

    // ═══════════════════════════════════════════════════════════════
    //  CfgMgr32: свойства PnP-узла без прав администратора
    //  (BusReportedDeviceDesc, FriendlyName, DeviceDesc, Parent)
    // ═══════════════════════════════════════════════════════════════
    [StructLayout(LayoutKind.Sequential)]
    private struct DevPropKey
    {
        public Guid FormatId;
        public uint PropertyId;
    }

    private const uint DevPropTypeString = 0x12;   // DEVPROP_TYPE_STRING

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Locate_DevNodeW(out uint devInst, string deviceId, uint flags);

    [DllImport("cfgmgr32.dll")]
    private static extern int CM_Get_DevNode_PropertyW(
        uint devInst, ref DevPropKey key, out uint propertyType,
        [Out] byte[]? buffer, ref uint size, uint flags);

    // fmtid PnP-свойств (те же, что в Диспетчере устройств)
    private static readonly Guid FmtDevice = new("a45c254e-df1c-4efd-8020-67d146a850e0");
    private static readonly Guid FmtBus    = new("540b947e-8b40-45bc-a8a2-6a0b894cbda2");
    private static readonly Guid FmtParent = new("4340a6c5-93fa-4706-972c-7b648008a5a7");

    private static readonly Dictionary<string, string> _propCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, uint>   _devCache  = new(StringComparer.OrdinalIgnoreCase);

    private static bool Locate(string instanceId, out uint dev)
    {
        if (_devCache.TryGetValue(instanceId, out dev))
            return dev != uint.MaxValue;

        if (CM_Locate_DevNodeW(out dev, instanceId, 0) == 0)
        {
            _devCache[instanceId] = dev;
            return true;
        }

        _devCache[instanceId] = uint.MaxValue;
        return false;
    }

    /// <summary>Читает строковое свойство PnP-узла. "" — свойства нет.</summary>
    private static string Prop(string instanceId, Guid formatId, uint propertyId)
    {
        var cacheKey = $"{instanceId}|{formatId}|{propertyId}";
        if (_propCache.TryGetValue(cacheKey, out var cached)) return cached;

        var value = "";
        if (Locate(instanceId, out var dev))
        {
            var key = new DevPropKey { FormatId = formatId, PropertyId = propertyId };
            uint type, size = 0;
            CM_Get_DevNode_PropertyW(dev, ref key, out type, null, ref size, 0);
            if (size > 0)
            {
                var buffer = new byte[size];
                if (CM_Get_DevNode_PropertyW(dev, ref key, out type, buffer, ref size, 0) == 0 &&
                    type == DevPropTypeString)
                    value = Encoding.Unicode.GetString(buffer).TrimEnd('\0').Trim();
            }
        }

        _propCache[cacheKey] = value;
        return value;
    }

    /// <summary>Название модели от самого устройства (USB product string).</summary>
    private static string BusReported(string id) => Prop(id, FmtBus, 4);

    /// <summary>Дружественное имя, которое показывает Диспетчер устройств.</summary>
    private static string FriendlyName(string id) => Prop(id, FmtDevice, 14);

    private static string DeviceDesc(string id) => Prop(id, FmtDevice, 2);

    private static string Manufacturer(string id) => Prop(id, FmtDevice, 13);

    private static string ParentOf(string id) => Prop(id, FmtParent, 8);

    // ═══════════════════════════════════════════════════════════════
    //  РЕЕСТР: HKLM\SYSTEM\CurrentControlSet\Enum\<InstanceID>
    //  FriendlyName / DeviceDesc / Mfg — те же строки, что в Диспетчере
    //  устройств. Раздел ...\Properties закрыт без прав администратора,
    //  а сами значения читаются обычным пользователем.
    // ═══════════════════════════════════════════════════════════════
    private static readonly Dictionary<string, string> _regCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Одно строковое значение из ветки Enum, очищенное от INF-обёртки.</summary>
    private static string RegistryValue(string instanceId, string valueName)
    {
        var cacheKey = instanceId + "|" + valueName;
        if (_regCache.TryGetValue(cacheKey, out var cached)) return cached;

        var result = "";
        try
        {
            using var node = Registry.LocalMachine.OpenSubKey(
                @"SYSTEM\CurrentControlSet\Enum\" + instanceId);

            if (node?.GetValue(valueName) is string raw)
                result = CleanInfString(raw);
        }
        catch { /* ветка недоступна — берём имя из другого источника */ }

        _regCache[cacheKey] = result;
        return result;
    }

    /// <summary>Первое непустое значение из списка (FriendlyName → DeviceDesc → …).</summary>
    private static string RegistryName(string instanceId, params string[] valueNames)
    {
        foreach (var valueName in valueNames)
        {
            var name = RegistryValue(instanceId, valueName);
            if (name.Length > 0) return name;
        }
        return "";
    }

    /// <summary>
    /// Модель из ветки Enum. FriendlyName приоритетнее, НО если он содержит
    /// системную заглушку ("HID Keyboard Device"), DeviceDesc проверяется
    /// обязательно — у геймерских клавиатур модель записана именно там:
    /// "@oem42.inf,%DeviceDescription%;Logitech G Pro Keyboard".
    /// </summary>
    private static string RegistryModelName(string instanceId)
    {
        foreach (var valueName in new[] { "FriendlyName", "DeviceDesc" })
        {
            var name = RegistryValue(instanceId, valueName);
            if (name.Length > 0 && !IsStubName(name)) return name;
        }
        return "";
    }

    /// <summary>
    /// Очищает строку из INF/реестра до коммерческого названия.
    /// Формат значения: "@oemXX.inf,%DeviceDescription%;Logitech G Pro Keyboard".
    /// Берём ВСЁ после последней ';' — именно там локализованная модель,
    /// а не служебный префикс с именем INF-файла и ключом ресурса.
    /// </summary>
    private static string CleanInfString(string raw)
    {
        var text = raw.Trim().Trim('"').Trim();

        var semicolon = text.LastIndexOf(';');
        if (semicolon >= 0)
        {
            // Хвост после ';' пуст — локализованного имени нет
            if (semicolon >= text.Length - 1) return "";
            text = text[(semicolon + 1)..].Trim();
        }

        // Остатки вида "@keyboard.inf,%key%" без текста — не название модели
        if (text.StartsWith('@') ||
            text.Contains(".inf,", StringComparison.OrdinalIgnoreCase))
            return "";

        return text.Trim().Trim('"').Trim();
    }

    // ═══════════════════════════════════════════════════════════════
    //  ФИЗИЧЕСКАЯ ЦЕПОЧКА УСТРОЙСТВА
    //  HID\MULTIMEDIA\... → USB\...&MI_01 → USB\VID_x&PID_y (реальное устройство)
    // ═══════════════════════════════════════════════════════════════

    /// <summary>Программные эмуляторы и виртуальные шины — не физические устройства.</summary>
    private static readonly string[] VirtualIdMarkers =
    {
        "LGHUBDEVICE", "LOGIDEVICE", "WMVIRTUALDEVICE", "CONVERTEDDEVICE",
        "BUTTONCONVERTER", "VIRTUAL", "SWD\\", "ROOT\\", "UMB\\"
    };

    /// <summary>Службы-эмуляторы ввода (макросы, виртуальные HID).</summary>
    private static readonly string[] VirtualServices =
    {
        "WmVirHid", "logi_joy_vir_hid", "buttonconverter"
    };

    private static bool IsVirtualId(string id)
        => VirtualIdMarkers.Any(m => id.Contains(m, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Физический корень периферии: USB-устройство (в т.ч. составное),
    /// Bluetooth-девайс или PS/2-порт. Всё остальное (ACPI-контроллеры,
    /// программные шины) периферией не считается.
    /// </summary>
    private static bool IsPhysicalRoot(string id)
    {
        // USB\VID_x&PID_y&MI_zz — это интерфейс составного устройства.
        // Физический корень — сам USB\VID_x&PID_y (без &MI_).
        if (id.StartsWith(@"USB\VID_", StringComparison.OrdinalIgnoreCase) &&
            !id.Contains("&MI_", StringComparison.OrdinalIgnoreCase))
            return true;

        if (id.StartsWith("BTHENUM\\", StringComparison.OrdinalIgnoreCase))
            return id.StartsWith("BTHENUM\\DEV_", StringComparison.OrdinalIgnoreCase);
        if (id.StartsWith(@"ACPI\PNP0303", StringComparison.OrdinalIgnoreCase) ||
            id.StartsWith(@"ACPI\PNP0F13", StringComparison.OrdinalIgnoreCase))
            return true;
        return false;
    }

    /// <summary>
    /// Цепочка от узла вверх до физического корня.
    /// null — устройство виртуальное, служебное или не имеет USB/BT-корня.
    /// </summary>
    private static List<string>? BuildChain(string nodeId)
    {
        if (string.IsNullOrWhiteSpace(nodeId)) return null;

        var chain = new List<string>();
        var cur = nodeId;

        for (int depth = 0; depth < 16; depth++)
        {
            if (IsVirtualId(cur)) return null;
            chain.Add(cur);

            if (IsPhysicalRoot(cur)) return chain;

            var parent = ParentOf(cur);
            if (string.IsNullOrEmpty(parent)) return null;

            // Дошли до шины/хаба, так и не найдя физического устройства
            if (parent.StartsWith(@"USB\ROOT_HUB", StringComparison.OrdinalIgnoreCase) ||
                parent.StartsWith(@"PCI\", StringComparison.OrdinalIgnoreCase) ||
                parent.StartsWith(@"ACPI\", StringComparison.OrdinalIgnoreCase))
                return null;

            cur = parent;
        }

        return null;
    }

    // ═══════════════════════════════════════════════════════════════
    //  РЕАЛЬНОЕ НАЗВАНИЕ МОДЕЛИ
    // ═══════════════════════════════════════════════════════════════

    /// <summary>Заглушки Windows, которые не являются названием модели.</summary>
    private static readonly string[] StubNames =
    {
        "hid-compliant", "hid keyboard device", "usb composite device",
        "usb input device", "usb receiver", "usb device", "composite device",
        "keyboard device", "pointing device", "mouse device", "ps/2",
        "root hub", "standard", "generic", "unknown", "ite device",
        "контроллер usb", "hid-совместим", "клавиатура hid", "usb-клавиатура",
        "usb-устройство ввода", "usb-составное устройство", "составное устройство",
        "устройство ввода", "устройство с интерфейсом hid", "usb-мышь",
        "input device", "unknown device", "неизвестное устройство",
        "hdi-совместимое", "hid-совместимое устройство", "usb-приемник", "usb-приёмник",
        "high definition audio bus", "audio device on high definition"
    };

    private static bool IsStubName(string name)
    {
        var n = name.ToLowerInvariant();
        return n.Length == 0 || StubNames.Any(s => n.Contains(s));
    }

    /// <summary>Производитель, который не несёт информации о модели.</summary>
    private static bool IsGenericMaker(string maker)
    {
        var m = maker.ToLowerInvariant();
        return m.Length == 0 ||
               m.StartsWith('(') ||                       // "(Standard …)", "(Универсальное …)"
               m.Contains("standard") || m.Contains("microsoft") ||
               m.Contains("generic")   || m.Contains("unknown") ||
               m.Contains("стандарт")  || m.Contains("универсальн") ||
               m.Contains("аудио устройство") || m.Contains("аудиоустройство");
    }

    private static bool IsVirtualName(string name)
    {
        var n = name.ToLowerInvariant();
        return n.Contains("virtual") || n.Contains("virtualbox") || n.Contains("vmware") ||
               n.Contains("ghub") || n.Contains("converted") || n.Contains("wmvir") ||
               n.Contains("emulat") || n.Contains("synthetic") ||
               n.Contains("виртуальн");
    }

    /// <summary>Первое осмысленное имя модели в цепочке узлов (сверху вниз).</summary>
    private static string RealModelName(List<string> chain)
    {
        for (int i = chain.Count - 1; i >= 0; i--)
        {
            var id = chain[i];

            // Порядок: строка от дескриптора устройства → FriendlyName
            // (имя из Диспетчера устройств) → реестр Enum (FriendlyName, затем
            // DeviceDesc) → DeviceDesc. RegistryModelName сам проверяет оба
            // значения и не останавливается на системной заглушке.
            var candidates = new[]
            {
                BusReported(id),
                FriendlyName(id),
                RegistryModelName(id),
                DeviceDesc(id)
            };

            foreach (var candidate in candidates)
            {
                if (!IsStubName(candidate)) return candidate;
            }
        }
        return "";
    }

    /// <summary>Имя описывает класс устройства, а не модель ("LIGHTSPEED Receiver").</summary>
    private static bool IsVagueModel(string name)
    {
        if (IsStubName(name)) return true;

        var n = name.ToLowerInvariant();
        return n.Contains("receiver") || n.Contains("lightspeed") || n.Contains("dongle") ||
               n.Contains("приемник") || n.Contains("приёмник");
    }

    /// <summary>Модель, производитель, физический корень и подсказка типа.</summary>
    private static (string Model, string Maker, string RootId, string TypeHint)
        DescribeDevice(List<string> chain)
    {
        var root = chain[^1];

        // Производитель: PnP-свойство, затем реестр (Mfg).
        var maker = Manufacturer(root);
        if (IsGenericMaker(maker)) maker = RegistryName(root, "Mfg");
        if (IsGenericMaker(maker)) maker = "";

        var model = RealModelName(chain);

        // Дескриптор молчит — пробуем имя из драйвера (INF).
        if (model.Length == 0)
        {
            var driverName = DriverDisplayName(root);
            if (!IsStubName(driverName)) model = driverName;
        }

        // Ресивер беспроводной мыши/клавиатуры сообщает только своё имя:
        // модель парного устройства Windows не хранит. Если установлен
        // вендорский каталог (Logitech G HUB), берём модель оттуда.
        var typeHint = "";
        if (IsVagueModel(model))
        {
            var vendor = VendorCatalogModel(root, out typeHint);
            if (vendor.Length > 0) model = vendor;
        }

        return (model, maker, root, typeHint);
    }

    private static string? CategoryFromVendor(string typeHint) => typeHint.ToUpperInvariant() switch
    {
        "MOUSE"    => "Мышь",
        "KEYBOARD" => "Клавиатура",
        _          => null   // COMBO и прочее — решаем по HID-классам
    };

    /// <summary>
    /// Склеивает бренд и модель: "Logitech" + "G Pro Keyboard"
    /// → "Logitech G Pro Keyboard". Если бренд уже присутствует в строке
    /// ("Realtek" + "Realtek(R) Audio"), второй раз не добавляется.
    /// Слова модели никогда не выбрасываются.
    /// </summary>
    private static string ComposeName(string maker, string model)
    {
        var name  = model.Trim();
        var brand = maker.Trim();

        if (brand.Length > 0 &&
            !name.StartsWith(brand, StringComparison.OrdinalIgnoreCase) &&
            !name.Contains(" " + brand, StringComparison.OrdinalIgnoreCase))
            name = brand + " " + name;

        // Схлопываем только лишние пробелы
        return string.Join(' ', name.Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    // ═══════════════════════════════════════════════════════════════
    //  ВЕНДОРСКИЙ КАТАЛОГ МОДЕЛЕЙ (необязательный источник)
    //  Ресивер сообщает только своё имя ("LIGHTSPEED Receiver"), поэтому
    //  модель парной мыши/клавиатуры Windows нигде не хранит. Каталог
    //  Logitech G HUB содержит соответствие "PID ресивера → модель"
    //  (C53F → G304 / G305). Читаем только на чтение; если каталога
    //  нет — шаг молча пропускается.
    // ═══════════════════════════════════════════════════════════════
    private static readonly Dictionary<string, (string Name, string Type)> _vendorModels
        = new(StringComparer.OrdinalIgnoreCase);
    private static bool _vendorCatalogLoaded;

    private static string VendorCatalogModel(string rootId, out string deviceType)
    {
        deviceType = "";

        // Каталог Logitech применим только к устройствам Logitech
        if (!rootId.Contains("VID_046D", StringComparison.OrdinalIgnoreCase)) return "";

        LoadVendorCatalog();

        var pid = PidOf(rootId);
        if (pid.Length == 0) return "";
        if (!_vendorModels.TryGetValue(pid, out var hit)) return "";

        deviceType = hit.Type;
        return hit.Name;
    }

    /// <summary>"USB\VID_046D&PID_C53F\5&..." → "C53F".</summary>
    private static string PidOf(string instanceId)
    {
        var i = instanceId.IndexOf("PID_", StringComparison.OrdinalIgnoreCase);
        if (i < 0 || i + 8 > instanceId.Length) return "";
        return instanceId.Substring(i + 4, 4);
    }

    private static void LoadVendorCatalog()
    {
        if (_vendorCatalogLoaded) return;
        _vendorCatalogLoaded = true;

        try
        {
            var programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            var depots = Path.Combine(programData, "LGHUB", "depots");
            if (!Directory.Exists(depots)) return;

            foreach (var depot in Directory.GetDirectories(depots))
            {
                var dir = Path.Combine(depot, "core", "data", "receivers");
                if (!Directory.Exists(dir)) continue;

                foreach (var file in Directory.GetFiles(dir, "*.json"))
                    ParseVendorCatalogFile(file);
            }
        }
        catch { /* каталога нет — работаем без него */ }
    }

    private static void ParseVendorCatalogFile(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (info.Length is 0 or > 4_000_000) return;

            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            WalkCatalog(doc.RootElement, 0);
        }
        catch { /* часть файлов каталога зашифрована — пропускаем */ }
    }

    private static void WalkCatalog(JsonElement element, int depth)
    {
        if (depth > 12) return;

        if (element.ValueKind == JsonValueKind.Object)
        {
            string? id = null, name = null, type = null;

            foreach (var prop in element.EnumerateObject())
            {
                if (prop.Value.ValueKind != JsonValueKind.String) continue;

                if (prop.NameEquals("modelId"))          id   = prop.Value.GetString();
                else if (prop.NameEquals("displayName")) name = prop.Value.GetString();
                else if (prop.NameEquals("deviceType"))  type = prop.Value.GetString();
            }

            if (id is { Length: 4 } && !string.IsNullOrWhiteSpace(name))
                _vendorModels.TryAdd(id, (name!, type ?? ""));

            foreach (var prop in element.EnumerateObject())
                WalkCatalog(prop.Value, depth + 1);
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
                WalkCatalog(item, depth + 1);
        }
    }

    // ─── Категории ─────────────────────────────────────────────────

    private static readonly string[] AudioMarkers =
    {
        "headset", "headphone", "head phones", "audio", "speaker", "microphone",
        "sound", "наушник", "гарнитур", "колонк", "микрофон", "динамик"
    };

    private static readonly string[] KeyboardMarkers =
    {
        "keyboard", "клавиатур", "keypad"
    };

    private static readonly string[] MouseMarkers =
    {
        "mouse", "mice", "receiver", "dongle", "trackball", "touchpad",
        "lightspeed", "мышь", "приемник", "приёмник"
    };

    private static readonly string[] GamepadMarkers =
    {
        "gamepad", "game pad", "game controller", "wireless controller",
        "игровой контроллер", "геймпад", "joystick", "джойстик",
        "xbox wireless", "xinput", "dualsense", "dualshock", "8bitdo",
        "steam controller", "nintendo switch", "switch pro", "pro controller"
    };

    private static bool HasAny(string text, string[] markers)
        => markers.Any(m => text.Contains(m, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Категория физического устройства. Одно устройство — одна категория,
    /// даже если оно отдаёт и клавиатурные, и мышиные HID-коллекции.
    /// </summary>
    private static string? Classify(string model, bool hasKeyboard, bool hasMouse)
    {
        if (HasAny(model, AudioMarkers))   return null;   // аудио в списке не собираем
        if (HasAny(model, GamepadMarkers)) return null;   // геймпады — отдельным методом
        if (HasAny(model, KeyboardMarkers)) return "Клавиатура";
        if (HasAny(model, MouseMarkers))    return "Мышь";

        if (hasMouse && !hasKeyboard) return "Мышь";
        if (hasKeyboard && !hasMouse) return "Клавиатура";
        if (hasMouse) return "Мышь";   // составной ресивер без явного имени — считаем мышью

        return null;
    }

    /// <summary>Устройство реально присутствует и работает.</summary>
    private static bool IsPresentAndHealthy(ManagementObject o, string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;

        var service = Str(o, "Service");
        if (VirtualServices.Any(s => service.Equals(s, StringComparison.OrdinalIgnoreCase)))
            return false;

        var status = Str(o, "Status");
        if (status.Equals("Error", StringComparison.OrdinalIgnoreCase) ||
            status.Equals("Disabled", StringComparison.OrdinalIgnoreCase) ||
            status.Equals("Degraded", StringComparison.OrdinalIgnoreCase))
            return false;

        var code = Str(o, "ConfigManagerErrorCode");
        if (!string.IsNullOrEmpty(code) && code != "0")
            return false;

        return true;
    }

    private sealed class InputGroup
    {
        public string Model = "";
        public string Maker = "";
        public string RootId = "";
        public string TypeHint = "";      // MOUSE / KEYBOARD из вендорского каталога
        public string KeyboardNodeId = "";
        public string MouseNodeId = "";
        public bool HasKeyboard;
        public bool HasMouse;
    }

    // ═══════════════════════════════════════════════════════════════
    //  ТЕМПЕРАТУРЫ CPU/GPU  →  LibreHardwareMonitorLib
    //
    //  Пакет: LibreHardwareMonitorLib (см. PcDiag.csproj).
    //  Computer открывается один раз и живёт всё время работы
    //  приложения: таймер MainForm опрашивает датчики раз в секунду,
    //  а повторный Open() на каждый тик стоил бы ~2 с.
    //
    //  CPU Package / Core Max читаются через ring0-драйвер LHM,
    //  поэтому приложение запускается с requireAdministrator.
    // ═══════════════════════════════════════════════════════════════

    private static readonly object _sensorGate = new();
    private static Computer? _sensors;
    private static DateTime _sensorRetryAfter = DateTime.MinValue;

    /// <summary>Текущие температуры. null — датчик недоступен.</summary>
    public readonly record struct TemperatureSnapshot(int? CpuCelsius, int? GpuCelsius);

    /// <summary>
    /// Свежие температуры CPU и GPU. Датчики обновляются при каждом
    /// вызове, поэтому метод рассчитан на вызов раз в секунду.
    /// </summary>
    public static TemperatureSnapshot ReadTemperatures()
    {
        lock (_sensorGate)
        {
            if (!EnsureSensors()) return default;

            try
            {
                _sensors!.Accept(new SensorUpdateVisitor());

                return new TemperatureSnapshot(
                    ReadTemperatureCore(_sensors, cpu: true),
                    ReadTemperatureCore(_sensors, cpu: false));
            }
            catch { return default; }
        }
    }

    /// <summary>Закрывает датчики (вызывается при выходе из приложения).</summary>
    public static void ShutdownTemperatures()
    {
        lock (_sensorGate)
        {
            try { _sensors?.Close(); } catch { /* драйвер уже выгружен */ }
            _sensors = null;
            _sensorRetryAfter = DateTime.MinValue;
        }
    }

    /// <summary>
    /// Открывает датчики заранее, чтобы первый тик таймера получил
    /// значения без задержки. Вызывается из Collect, идёт параллельно WMI.
    /// </summary>
    public static void WarmUpTemperatures()
        => _ = Task.Run(() => { try { ReadTemperatures(); } catch { } });

    /// <summary>Открывает Computer при первом обращении. false — недоступно.</summary>
    private static bool EnsureSensors()
    {
        if (_sensors is not null) return true;

        // После неудачи не пытаемся открыть драйвер каждую секунду
        if (DateTime.UtcNow < _sensorRetryAfter) return false;

        try
        {
            var computer = new Computer
            {
                IsCpuEnabled = true,
                IsGpuEnabled = true
            };

            computer.Open();
            _sensors = computer;
            return _sensors is not null;
        }
        catch
        {
            _sensorRetryAfter = DateTime.UtcNow.AddSeconds(30);
            return false;
        }
    }

    /// <summary>Порядок предпочтения датчиков температуры CPU.</summary>
    private static readonly string[] CpuTemperatureSensors =
    {
        "Core Max", "CPU Package", "Core Average", "Tctl/Tdie", "CCD1 (Tdie)", "CPU Core #1"
    };

    /// <summary>Датчики температуры GPU. Hot Spot намеренно не берём.</summary>
    private static readonly string[] GpuTemperatureSensors =
    {
        "GPU Core", "GPU Temperature", "GPU Diode"
    };

    private sealed class SensorUpdateVisitor : IVisitor
    {
        public void VisitComputer(IComputer computer) => computer.Traverse(this);

        public void VisitHardware(IHardware hardware)
        {
            hardware.Update();
            foreach (var sub in hardware.SubHardware) sub.Accept(this);
        }

        public void VisitSensor(ISensor sensor) { }
        public void VisitParameter(IParameter parameter) { }
    }

    /// <summary>Температура CPU или GPU в °C. null — датчик недоступен.</summary>
    private static int? ReadTemperatureCore(Computer computer, bool cpu)
    {
        var preferred = cpu ? CpuTemperatureSensors : GpuTemperatureSensors;

        foreach (var name in preferred)
        {
            foreach (var hardware in computer.Hardware)
            {
                if (cpu && hardware.HardwareType != HardwareType.Cpu) continue;

                if (!cpu && hardware.HardwareType is not (HardwareType.GpuNvidia
                                                       or HardwareType.GpuAmd
                                                       or HardwareType.GpuIntel))
                    continue;

                var value = FindTemperature(hardware, name);
                if (value is not null) return value;
            }
        }

        return null;
    }

    private static int? FindTemperature(IHardware hardware, string name)
    {
        foreach (var sensor in hardware.Sensors)
        {
            if (sensor.SensorType != SensorType.Temperature) continue;
            if (!sensor.Name.Contains(name, StringComparison.OrdinalIgnoreCase)) continue;
            if (sensor.Value is not float value) continue;
            if (float.IsNaN(value) || value <= 0) continue;

            return (int)Math.Round(value);
        }

        // Датчики части устройств лежат во вложенных подустройствах
        foreach (var sub in hardware.SubHardware)
        {
            var value = FindTemperature(sub, name);
            if (value is not null) return value;
        }

        return null;
    }

    // ═══════════════════════════════════════════════════════════════
    //  1. ПРОЦЕССОР  →  SELECT * FROM Win32_Processor
    // ═══════════════════════════════════════════════════════════════
    private static void AddCpu(List<HardwareItem> list)
    {
        // В Win32_Processor поля DriverVersion нет — берём драйвер ЦП
        // точечным запросом только по классу PROCESSOR.
        EnsureDriverClasses("PROCESSOR");
        var cpuDriver = _driverById.Values.FirstOrDefault();

        foreach (var o in Query("Win32_Processor"))
        {
            var name = PickName(o);
            if (string.IsNullOrWhiteSpace(name)) continue;

            var parts = new List<string> { name };

            var cores   = Str(o, "NumberOfCores");
            var threads = Str(o, "NumberOfLogicalProcessors");
            var mhz     = Str(o, "MaxClockSpeed");

            if (!string.IsNullOrEmpty(cores))   parts.Add($"{cores} ядер");
            if (!string.IsNullOrEmpty(threads)) parts.Add($"{threads} потоков");
            if (!string.IsNullOrEmpty(mhz))     parts.Add($"{mhz} МГц");

            list.Add(new HardwareItem(
                "Процессор",
                string.Join(" · ", parts),
                string.IsNullOrEmpty(cpuDriver.Version) ? "—" : cpuDriver.Version,
                cpuDriver.Date ?? "—",
                "🧠"));
        }
    }

    // ═══════════════════════════════════════════════════════════════
    //  2. ВИДЕОКАРТА  →  SELECT * FROM Win32_VideoController
    // ═══════════════════════════════════════════════════════════════
    private static void AddGpu(List<HardwareItem> list)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var o in Query("Win32_VideoController"))
        {
            var name = PickName(o);
            if (string.IsNullOrWhiteSpace(name)) continue;
            if (IsVirtualName(name)) continue;      // RDP/виртуальные адаптеры
            if (!seen.Add(name)) continue;          // дубликаты одной карты

            var driver = DriverResolver.Normalize(Str(o, "DriverVersion"), name);
            var date   = DriverResolver.PrettyDate(Str(o, "DriverDate"));

            list.Add(new HardwareItem("Видеокарта", name, driver, date, "🎮"));
        }
    }

    // ═══════════════════════════════════════════════════════════════
    //  3. ОПЕРАТИВНАЯ ПАМЯТЬ  →  SELECT * FROM Win32_PhysicalMemory
    // ═══════════════════════════════════════════════════════════════
    private static void AddRam(List<HardwareItem> list)
    {
        long totalBytes = 0;
        var speeds  = new HashSet<string>();
        var types   = new HashSet<string>();
        int modules = 0;

        foreach (var o in Query("Win32_PhysicalMemory"))
        {
            if (long.TryParse(Str(o, "Capacity"), out var cap)) totalBytes += cap;

            // ConfiguredClockSpeed — фактическая частота; Speed — паспортная
            var sp = Str(o, "ConfiguredClockSpeed");
            if (string.IsNullOrEmpty(sp) || sp == "0") sp = Str(o, "Speed");
            if (!string.IsNullOrEmpty(sp) && sp != "0") speeds.Add(sp);

            var t = MemType(Str(o, "SMBIOSMemoryType"));
            if (!string.IsNullOrEmpty(t)) types.Add(t);

            modules++;
        }

        if (totalBytes <= 0) return;

        var gb = totalBytes / 1024.0 / 1024 / 1024;
        var parts = new List<string> { $"{gb:0.#} ГБ" };
        if (types.Count  > 0) parts.Add(string.Join("/", types));
        if (speeds.Count > 0) parts.Add($"{string.Join("/", speeds)} МГц");
        if (modules      > 0) parts.Add($"{modules} {Plural(modules, "модуль", "модуля", "модулей")}");

        list.Add(new HardwareItem("Память", string.Join(" · ", parts), "—", "—", "🧩"));
    }

    private static string MemType(string code) => code switch
    {
        "20" => "DDR",  "21" => "DDR2", "24" => "DDR3",
        "26" => "DDR4", "34" => "DDR5", _    => ""
    };

    // ═══════════════════════════════════════════════════════════════
    //  4. НАКОПИТЕЛИ  →  SELECT * FROM Win32_DiskDrive
    // ═══════════════════════════════════════════════════════════════
    private static void AddDisks(List<HardwareItem> list)
    {
        foreach (var d in Query("Win32_DiskDrive"))
        {
            // В Win32_DiskDrive поле Name — это путь (\\.\PHYSICALDRIVE2),
            // поэтому берём именно модель, а Caption как резерв
            var model = FirstNonEmpty(Str(d, "Model"), Str(d, "Caption"));
            if (string.IsNullOrWhiteSpace(model)) continue;

            var sizeGb = long.TryParse(Str(d, "Size"), out var size)
                ? size / 1024.0 / 1024 / 1024
                : 0;

            var parts = new List<string> { model };
            if (sizeGb > 0) parts.Add($"{sizeGb:0} ГБ");

            var firmware = Str(d, "FirmwareRevision");
            list.Add(new HardwareItem(
                "Накопитель",
                string.Join(" · ", parts),
                string.IsNullOrEmpty(firmware) ? "—" : firmware,
                "—",
                "💾"));
        }
    }

    // ═══════════════════════════════════════════════════════════════
    //  5. АУДИОУСТРОЙСТВА  →  SELECT * FROM Win32_SoundDevice
    //
    //  Win32_SoundDevice даёт только базовое имя ("USB Audio Device"),
    //  поэтому имя модели уточняется тем же глубоким резолвером, что
    //  и для клавиатур/мышей: PnP-цепочка → устройство → реестр Enum.
    //  В итоге вместо "USB Audio Device" выводится "Vault Green".
    //
    //  Физические корни аудио: HDAUDIO-кодек (Realtek/NVIDIA/AMD),
    //  USB\VID_x&PID_y и BTHENUM\DEV_… . Виртуальные шины (ROOT\,
    //  SWD\, Steam Streaming, NVIDIA Virtual Audio) отбрасываются.
    // ═══════════════════════════════════════════════════════════════

    /// <summary>Физические корни аудиоустройств (нужны, чтобы гарнитура
    /// с кнопками не всплыла ещё и как клавиатура).</summary>
    private static readonly HashSet<string> _audioRoots = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Заглушки аудио: имя класса вместо модели.</summary>
    private static readonly string[] AudioStubNames =
    {
        "usb audio device", "audio device", "usb sound device", "sound device",
        "high definition audio device", "audio endpoint", "аудиоустройство",
        "звуковое устройство", "usb-аудиоустройство", "аудио-устройство"
    };

    /// <summary>Точное сравнение: "Realtek High Definition Audio" — не заглушка.</summary>
    private static bool IsAudioStub(string name)
        => AudioStubNames.Any(s => name.Equals(s, StringComparison.OrdinalIgnoreCase));

    private static void AddSoundDevices(List<HardwareItem> list)
    {
        EnsureDriverClasses("MEDIA");
        _audioRoots.Clear();

        var seenRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var o in Query("Win32_SoundDevice"))
        {
            var id      = FirstNonEmpty(Str(o, "PNPDeviceID"), Str(o, "DeviceID"));
            var rawName = FirstNonEmpty(Str(o, "Name"), Str(o, "Caption"));

            if (id.Length == 0 && rawName.Length == 0) continue;
            if (!IsPresentAndHealthy(o, FirstNonEmpty(rawName, id))) continue;

            // Виртуальные аудиошины: ROOT\, SWD\, Steam Streaming, NVIDIA Virtual Audio
            if (IsVirtualId(id) || IsVirtualName(rawName)) continue;
            if (id.StartsWith(@"ROOT\", StringComparison.OrdinalIgnoreCase) ||
                id.StartsWith(@"SWD\", StringComparison.OrdinalIgnoreCase)) continue;

            var chain  = BuildAudioChain(id);
            var rootId = chain is { Count: > 0 } ? chain[^1] : id;
            if (rootId.Length == 0) continue;
            if (!seenRoots.Add(rootId)) continue;      // один кодек — одна строка

            var name = ResolveAudioName(id, rawName, chain);
            if (name.Length == 0) continue;

            // Гарнитура/микрофон: запоминаем корень, чтобы HID-коллекции
            // её кнопок не попали в клавиатуры/мыши
            _audioRoots.Add(rootId);

            var maker = Str(o, "Manufacturer");
            if (IsGenericMaker(maker)) maker = "";

            var (version, date) = LookupDriver(id);

            list.Add(new HardwareItem(
                "Аудио",
                ComposeName(maker, name),
                version ?? "—",
                version is null ? "—" : date,
                "🎧"));
        }
    }

    /// <summary>Цепочка аудиоустройства до физического корня (HDAUDIO/USB/BT).</summary>
    private static List<string>? BuildAudioChain(string nodeId)
    {
        if (string.IsNullOrWhiteSpace(nodeId)) return null;

        var chain = new List<string>();
        var cur = nodeId;

        for (int depth = 0; depth < 16; depth++)
        {
            if (IsVirtualId(cur)) return null;
            chain.Add(cur);

            // HDAUDIO-кодек — сам физическое устройство, родитель у него PCI-шина
            if (cur.StartsWith("HDAUDIO\\", StringComparison.OrdinalIgnoreCase)) return chain;

            if (IsPhysicalRoot(cur)) return chain;

            var parent = ParentOf(cur);
            if (string.IsNullOrEmpty(parent)) return null;

            if (parent.StartsWith(@"USB\ROOT_HUB", StringComparison.OrdinalIgnoreCase) ||
                parent.StartsWith(@"PCI\", StringComparison.OrdinalIgnoreCase) ||
                parent.StartsWith(@"ACPI\", StringComparison.OrdinalIgnoreCase))
                return null;

            cur = parent;
        }

        return null;
    }

    /// <summary>Коммерческое имя аудио: PnP/реестр → имя из Win32_SoundDevice.</summary>
    private static string ResolveAudioName(string id, string fallback, List<string>? chain)
    {
        // 1. Тот же глубокий резолвер, что у клавиатур и мышей
        var deep = chain is null ? "" : RealModelName(chain);
        if (deep.Length > 0) return deep;

        // 2. Имя самого WMI-объекта, если это не заглушка класса
        var name = fallback.Trim();
        return IsAudioStub(name) ? "" : name;
    }

    // ═══════════════════════════════════════════════════════════════
    //  ЭКЗЕМПЛЯРЫ Win32_PnPEntity: один запрос на всё сканирование
    //  Клавиатуры/мыши и геймпады берут данные из одного и того же
    //  набора, поэтому WMI-класс опрашивается ровно один раз.
    // ═══════════════════════════════════════════════════════════════
    private static readonly List<ManagementObject> _pnpAll = new();
    private static readonly Dictionary<string, string> _pnpCaption = new(StringComparer.OrdinalIgnoreCase);

    private static List<ManagementObject> PnpEntities()
    {
        if (_pnpAll.Count > 0) return _pnpAll;

        _pnpAll.AddRange(Query("Win32_PnPEntity"));

        foreach (var o in _pnpAll)
        {
            var id = Str(o, "PNPDeviceID");
            if (id.Length == 0) continue;

            var caption = FirstNonEmpty(Str(o, "Caption"), Str(o, "Name"));
            if (caption.Length > 0) _pnpCaption[id] = caption;
        }

        return _pnpAll;
    }

    // ═══════════════════════════════════════════════════════════════
    //  6. КЛАВИАТУРЫ И МЫШИ  →  Win32_PnPEntity
    //
    //  Клавиатуры ищутся по СЛУЖБЕ, а не только по PNPClass:
    //      Service='kbdhid'   — USB/Bluetooth HID-клавиатуры
    //      Service='i8042prt' — PS/2 (клавиатура и тачпад)
    //  Это гарантированно охватывает физические устройства, включая
    //  те, у которых PNPClass не проставлен.
    //
    //  Почему не Win32_Keyboard/Win32_PointingDevice: они отдают
    //  "Enhanced (101- or 102-key)" и "HID-compliant mouse" — заглушки.
    //  Имя модели резолвится тем же универсальным методом, что и у
    //  аудио: PnP-свойства → реестр Enum (FriendlyName, затем
    //  DeviceDesc) → Caption родительского USB-узла.
    // ═══════════════════════════════════════════════════════════════
    private static void AddInputDevices(List<HardwareItem> list)
    {
        EnsureDriverClasses("KEYBOARD", "MOUSE");
        var groups = new Dictionary<string, InputGroup>(StringComparer.OrdinalIgnoreCase);

        foreach (var o in PnpEntities())
        {
            var nodeId   = Str(o, "PNPDeviceID");
            var pnpClass = Str(o, "PNPClass");
            var service  = Str(o, "Service");

            // Тачпад PS/2 тоже висит на i8042prt — различаем по классу/службе
            var isMouse = pnpClass.Equals("Mouse", StringComparison.OrdinalIgnoreCase) ||
                          service.Equals("mouhid", StringComparison.OrdinalIgnoreCase);

            var isKeyboard = !isMouse &&
                (pnpClass.Equals("Keyboard", StringComparison.OrdinalIgnoreCase) ||
                 service.Equals("kbdhid",   StringComparison.OrdinalIgnoreCase) ||
                 service.Equals("i8042prt", StringComparison.OrdinalIgnoreCase));

            if (!isMouse && !isKeyboard) continue;

            var chain = BuildChain(nodeId);
            if (chain is null) continue;                       // виртуальное/служебное
            if (!IsPresentAndHealthy(o, Str(o, "Name"))) continue;

            var (model, maker, rootId, typeHint) = DescribeDevice(chain);
            if (_audioRoots.Contains(rootId)) continue;        // гарнитура — уже в «Аудио»

            // Клавиатура: общий резолвер не нашёл модель — читаем ветку Enum
            // по правилу "FriendlyName, иначе DeviceDesc", затем Caption
            // родительского USB-узла и имя из INF-драйвера.
            if (isKeyboard && model.Length == 0)
            {
                var keyboardModel = ResolveKeyboardModel(chain);
                if (keyboardModel.Length > 0) model = keyboardModel;
            }

            if (model.Length == 0 || IsVirtualName(model)) continue;   // нет модели — не выводим

            if (!groups.TryGetValue(rootId, out var g))
            {
                groups[rootId] = g = new InputGroup
                {
                    Model = model,
                    Maker = maker,
                    RootId = rootId,
                    TypeHint = typeHint
                };
            }
            else
            {
                if (g.TypeHint.Length == 0) g.TypeHint = typeHint;

                // Модель могла не найтись на первом узле — добираем её
                // с другого HID-узла того же физического устройства
                if (g.Model.Length == 0) g.Model = model;
            }

            g.HasMouse    |= isMouse;
            g.HasKeyboard |= !isMouse;
            if (isMouse && g.MouseNodeId.Length == 0)      g.MouseNodeId = nodeId;
            if (!isMouse && g.KeyboardNodeId.Length == 0)  g.KeyboardNodeId = nodeId;
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var g in groups.Values)
        {
            // Вендорский каталог знает точный тип устройства за ресивером;
            // иначе определяем категорию по имени модели и HID-классам.
            var category = CategoryFromVendor(g.TypeHint)
                           ?? Classify(g.Model, g.HasKeyboard, g.HasMouse);
            if (category is null) continue;

            var name = ComposeName(g.Maker, g.Model);

            // Страховка: "[бренд] USB Input Device" и прочие заглушки в список не попадают
            if (IsStubName(name)) continue;
            if (!seen.Add(name)) continue;

            // Драйвер берём у узла нужной категории, а не у чужой HID-коллекции
            var driverNode = category == "Мышь" ? g.MouseNodeId : g.KeyboardNodeId;
            var (version, date) = LookupDriver(driverNode);

            list.Add(new HardwareItem(
                category, name,
                version ?? "Подключено",
                version is null ? "—" : date,
                category == "Мышь" ? "🖱" : "⌨"));
        }
    }

    /// <summary>
    /// Модель клавиатуры. По каждому узлу цепочки читается реестр Enum:
    /// сначала FriendlyName, затем DeviceDesc (оба проверяются даже если
    /// первый — системная заглушка). Если в реестре только заглушки,
    /// берётся Caption родительского USB-узла, затем имя из INF-драйвера.
    /// </summary>
    private static string ResolveKeyboardModel(List<string> chain)
    {
        for (int i = chain.Count - 1; i >= 0; i--)
        {
            var id = chain[i];

            var reg = RegistryModelName(id);
            if (reg.Length > 0 && !IsVagueModel(reg)) return reg;

            foreach (var candidate in new[] { BusReported(id), FriendlyName(id), DeviceDesc(id) })
            {
                if (IsStubName(candidate) || IsVagueModel(candidate)) continue;
                return candidate;
            }
        }

        var caption = UsbParentCaption(chain);
        if (caption.Length > 0) return caption;

        var driver = DriverDisplayName(chain[^1]);
        return IsStubName(driver) || IsVagueModel(driver) ? "" : driver;
    }

    /// <summary>Caption физического USB-корня (родительский USB-узел).</summary>
    private static string UsbParentCaption(List<string> chain)
    {
        for (int i = chain.Count - 1; i >= 0; i--)
        {
            var id = chain[i];
            if (!id.StartsWith(@"USB\VID_", StringComparison.OrdinalIgnoreCase)) continue;

            if (!_pnpCaption.TryGetValue(id, out var caption)) continue;
            if (IsStubName(caption) || IsVagueModel(caption)) continue;
            return caption;
        }
        return "";
    }

    // ═══════════════════════════════════════════════════════════════
    //  7. ГЕЙМПАДЫ  →  Win32_PnPEntity
    //     PNPClass='HIDClass' OR PNPClass='XboxComposite'
    //
    //  Win32_JoystickController отсутствует во многих сборках Windows
    //  (на этой сборке класс не зарегистрирован), поэтому надёжный
    //  источник — PnP-дерево. Имя модели резолвится тем же универсальным
    //  методом DescribeDevice, что и у клавиатур/мышей. Служебные узлы
    //  (system controller, bus, synthetic) отсекаются маркерами.
    // ═══════════════════════════════════════════════════════════════
    private static readonly string[] GamepadExclusions =
    {
        "system controller", "host controller", "usb controller",
        "root hub", "bus", "enumerator", "vendor-defined",
        "consumer control", "usb input device", "event filter"
    };

    private static bool LooksLikeGamepad(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        if (HasAny(text, GamepadExclusions)) return false;
        return HasAny(text, GamepadMarkers);
    }

    private static void AddGamepads(List<HardwareItem> list)
    {
        EnsureDriverClasses("HIDCLASS", "XBOXCOMPOSITE");
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var o in PnpEntities())
        {
            var pnpClass = Str(o, "PNPClass");
            if (!pnpClass.Equals("HIDClass", StringComparison.OrdinalIgnoreCase) &&
                !pnpClass.Equals("XboxComposite", StringComparison.OrdinalIgnoreCase))
                continue;

            var nodeId = Str(o, "PNPDeviceID");
            var chain  = BuildChain(nodeId);
            if (chain is null) continue;
            if (!IsPresentAndHealthy(o, Str(o, "Name"))) continue;

            var (model, maker, rootId, _) = DescribeDevice(chain);
            if (_audioRoots.Contains(rootId)) continue;        // гарнитура — уже в «Аудио»
            if (model.Length == 0 || IsVirtualName(model)) continue;
            if (HasAny(model, AudioMarkers)) continue;

            if (!LooksLikeGamepad(model) && !LooksLikeGamepad(Str(o, "Name"))) continue;

            var name = ComposeName(maker, model);
            if (!seen.Add(name)) continue;

            var (version, date) = LookupDriver(nodeId);

            list.Add(new HardwareItem(
                "Геймпад", name,
                version ?? "Подключено",
                version is null ? "—" : date,
                "🕹"));
        }
    }

    // ─── Русские склонения: 1 модуль / 2 модуля / 5 модулей ──────────
    private static string Plural(int n, string one, string few, string many)
    {
        var mod100 = n % 100;
        var mod10  = n % 10;
        if (mod100 is >= 11 and <= 14) return many;
        if (mod10 == 1) return one;
        if (mod10 is >= 2 and <= 4) return few;
        return many;
    }
}
