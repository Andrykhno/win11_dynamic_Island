using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using Win11DynamicIsland.Core;

namespace Win11DynamicIsland.Ui;

/// <summary>
/// Interface language: Russian (source strings) or English. Russian text is the key;
/// in English mode it is looked up in the dictionary below.
/// </summary>
public static class Loc
{
    public static bool En => SettingsStore.Current.Language == "en";
    public static CultureInfo Culture => CultureInfo.GetCultureInfo(En ? "en-GB" : "ru-RU");

    /// <summary>Translate a Russian UI string (returned unchanged in Russian mode or if unknown).</summary>
    public static string T(string ru) => En && Map.TryGetValue(ru, out var en) ? en : ru;

    /// <summary>Translate a format string, then fill it.</summary>
    public static string F(string ru, params object[] args) => string.Format(Culture, T(ru), args);

    /// <summary>Translate every static text in a loaded visual tree (labels, buttons, tooltips).</summary>
    public static void Apply(DependencyObject root)
    {
        if (!En) return;
        Walk(root);
    }

    private static void Walk(DependencyObject d)
    {
        switch (d)
        {
            case TextBlock tb:
                if (tb.Inlines.Count > 1 || tb.Inlines.FirstInline is Run { Name: not "" })
                {
                    foreach (var run in tb.Inlines.OfType<Run>().ToList()) run.Text = T(run.Text);
                }
                else if (!string.IsNullOrEmpty(tb.Text)) tb.Text = T(tb.Text);
                break;
            case ContentControl cc when cc.Content is string s:
                cc.Content = T(s);
                break;
        }
        if (d is FrameworkElement fe && fe.ToolTip is string tip) fe.ToolTip = T(tip);
        foreach (var child in LogicalTreeHelper.GetChildren(d).OfType<DependencyObject>().ToList()) Walk(child);
    }

    /// <summary>Strings used inside control templates (on/off toggle).</summary>
    public static void ApplyResources()
    {
        var r = Application.Current.Resources;
        r["S.On"] = T("Вкл");
        r["S.Off"] = T("Выкл");
    }

    private static readonly Dictionary<string, string> Map = new()
    {
        // Tabs and headers
        ["Главная"] = "Home", ["Музыка"] = "Music", ["Свет"] = "Light", ["Система"] = "System", ["Настройки"] = "Settings",
        ["Остров"] = "Island", ["Данные"] = "Data", ["Интернет"] = "Internet", ["Права администратора"] = "Administrator rights",
        ["Подсветка ПК"] = "PC lighting", ["Яркость мониторов"] = "Monitor brightness", ["Процессор"] = "Processor",
        ["Видеокарта"] = "Graphics card", ["Цвет акцента"] = "Accent color", ["Город для погоды"] = "City for weather",
        ["Язык"] = "Language",

        // Common
        ["Вкл"] = "On", ["Выкл"] = "Off", ["Сохранить"] = "Save", ["Назад"] = "Previous", ["Вперёд"] = "Next",
        ["Пауза / воспроизведение"] = "Play / pause", ["Перемешать"] = "Shuffle", ["Повтор"] = "Repeat",
        ["Повтор: плейлист"] = "Repeat: playlist", ["Повтор: песня"] = "Repeat: song", ["Повтор: выкл"] = "Repeat: off",
        ["Открыть плеер"] = "Open player", ["Ничего не играет"] = "Nothing playing",
        ["Ничего не играет. Включите музыку в любом плеере."] = "Nothing is playing. Start music in any player.",
        ["Свой цвет"] = "Custom color", ["HEX, применяется сразу"] = "HEX, applied instantly", ["Выбран"] = "Selected",
        ["Янтарь"] = "Amber", ["Киноварь"] = "Cinnabar", ["Ультрамарин"] = "Ultramarine", ["Оливковый"] = "Olive",

        // Settings
        ["Запуск с Windows"] = "Start with Windows", ["Погода"] = "Weather", ["Тексты песен"] = "Lyrics",
        ["Корзина на рабочем столе"] = "Recycle bin on desktop", ["Погода выключена"] = "Weather is off",
        ["Всё хранится только на этом ПК, в папке"] = "Everything is stored on this PC only, in",
        ["settings.json · настройки"] = "settings.json · settings", ["cache · погода и тексты песен"] = "cache · weather and lyrics",
        ["logs · журнал ошибок"] = "logs · error log",
        ["api.open-meteo.com · погода по координатам города"] = "api.open-meteo.com · weather for the city",
        ["lrclib.net · тексты песен по названию трека"] = "lrclib.net · lyrics by track name",
        ["Удалить все данные"] = "Delete all data", ["Нажмите ещё раз для удаления"] = "Click again to delete",
        ["Удалятся настройки, кэш погоды и текстов, журнал и автозапуск."] = "Settings, weather and lyrics cache, log and autostart will be removed.",
        ["Данные удалены, настройки сброшены."] = "Data deleted, settings reset.", ["Не всё удалилось: "] = "Not everything was deleted: ",
        ["Ищу город…"] = "Looking up the city…", ["Город не найден."] = "City not found.", ["Сохранено: "] = "Saved: ",
        ["Нет связи с сервером погоды."] = "Cannot reach the weather server.",
        ["Разовая настройка"] = "One-time setup", ["Повторить настройку"] = "Run setup again",
        ["Один раз подтвердите окно Windows: откроется глубокое затемнение и тёплый ночной свет, FPS в играх и полный доступ OpenRGB к подсветке. Дальше программа работает без прав."] =
            "Confirm the Windows prompt once: this unlocks deep dimming and a warm night light, in-game FPS and full OpenRGB access. The app keeps running without elevation afterwards.",
        ["Подтвердите окно Windows…"] = "Confirm the Windows prompt…",
        ["Готово. Выйдите из Windows и войдите снова, чтобы заработало глубокое затемнение."] = "Done. Sign out of Windows and back in for deep dimming to take effect.",
        ["Не получилось или отменено. Подробности в журнале."] = "Failed or cancelled. See the log for details.",
        ["Сделано: глубокое затемнение, FPS и OpenRGB с полными правами включены."] = "Done: deep dimming, FPS and full-rights OpenRGB are enabled.",

        // Home toggles
        ["Тёмная тема"] = "Dark theme", ["Микрофон"] = "Microphone", ["Ночной свет"] = "Night light", ["Корзина"] = "Recycle bin",
        ["Просмотр корзины"] = "View recycle bin", ["Очистить корзину"] = "Empty recycle bin", ["Нажмите ещё раз"] = "Click again", ["Очищаю…"] = "Emptying…",
        ["Кабель"] = "Cable", ["Нет сети"] = "No network", ["Нет адаптера"] = "No adapter", ["Нет"] = "None", ["Пусто"] = "Empty",
        ["Ощущается {0} · {1} м/с"] = "Feels like {0} · {1} m/s",

        // Weather
        ["Ясно"] = "Clear", ["Почти ясно"] = "Mostly clear", ["Переменная облачность"] = "Partly cloudy", ["Пасмурно"] = "Overcast",
        ["Туман"] = "Fog", ["Морось"] = "Drizzle", ["Дождь"] = "Rain", ["Снег"] = "Snow", ["Ливень"] = "Showers",
        ["Снегопад"] = "Snowfall", ["Гроза"] = "Thunderstorm",

        // Lyrics
        ["Тексты песен выключены в настройках."] = "Lyrics are turned off in settings.", ["Текст не найден."] = "No lyrics found.",
        ["Этот плеер не даёт перематывать"] = "This player does not allow seeking",

        // Light
        ["Выключить"] = "Turn off", ["Включить"] = "Turn on", ["Выключить подсветку"] = "Turn lighting off",
        ["Повторять цвет экрана"] = "Follow the screen color",
        ["Устройство вывода"] = "Output device", ["Звук пойдёт на выбранное устройство"] = "Sound plays on the selected device",
        ["Готово"] = "Done", ["Динамики"] = "Speakers", ["Сейчас"] = "Current", ["Устройства вывода не найдены."] = "No output devices found.", ["Экран:"] = "Screen:",
        ["Запустить OpenRGB"] = "Start OpenRGB", ["Проверить снова"] = "Check again", ["Запускаю OpenRGB…"] = "Starting OpenRGB…",
        ["OpenRGB установлен, но не запущен. Запустите его, и остров подключится."] = "OpenRGB is installed but not running. Start it and the island will connect.",
        ["Подсветкой управляет бесплатная программа OpenRGB. Установите её с openrgb.org, один раз запустите от администратора, чтобы она нашла плату MSI, и включите SDK Server. MSI Center при этом нужно закрыть."] =
            "Lighting is controlled by the free OpenRGB app. Install it from openrgb.org, run it once as administrator so it finds the MSI board, and enable SDK Server. Close MSI Center.",
        [" Если окно OpenRGB открылось, включите в нём SDK Server."] = " If the OpenRGB window opened, enable SDK Server there.",
        ["OpenRGB не нашёл устройств. Запустите его один раз от администратора."] = "OpenRGB found no devices. Run it once as administrator.",
        ["Плата"] = "Motherboard", ["Память"] = "Memory", ["Охлаждение"] = "Cooling", ["Лента"] = "LED strip",
        ["Клавиатура"] = "Keyboard", ["Мышь"] = "Mouse", ["Гарнитура"] = "Headset", ["Устройство"] = "Device",
        ["Мониторы не найдены."] = "No monitors found.", ["Все мониторы"] = "All monitors",
        ["Нет DDC/CI: меняется только яркость картинки"] = "No DDC/CI: only the picture brightness changes",
        ["Монитор {0}"] = "Monitor {0}",

        // Recycle bin on the island
        ["Отпустите, чтобы удалить в корзину"] = "Release to move to the recycle bin", ["Удаляю…"] = "Deleting…",
        ["В корзине: "] = "In the bin: ", ["В корзине: {0} шт."] = "In the bin: {0} items", ["Удалено {0} из {1}"] = "Deleted {0} of {1}",

        // System
        ["нагрузка"] = "load", ["последняя минута"] = "last minute", ["Температура"] = "Temperature",
        ["нужны права администратора"] = "needs administrator rights",
        ["Windows не отдаёт температуру процессора обычным программам"] = "Windows does not expose CPU temperature to regular apps",
        ["Драйвер видеокарты не отдаёт датчики (нужна видеокарта AMD с драйвером Adrenalin)."] = "The graphics driver does not expose sensors (needs an AMD card with the Adrenalin driver).",
        ["Хотспот"] = "Hotspot", ["Видеопамять"] = "VRAM", ["Мощность"] = "Power", ["Вентилятор"] = "Fan", ["Частота"] = "Clock",
        [" ГБ"] = " GB", [" МБ"] = " MB", [" КБ"] = " KB", [" Б"] = " B", [" Вт"] = " W", [" об/мин"] = " rpm", [" МГц"] = " MHz",
        ["ЦП {0}%  ·  ГП {1}%{2}  ·  ОЗУ {3}/{4} ГБ"] = "CPU {0}%  ·  GPU {1}%{2}  ·  RAM {3}/{4} GB",

        // Tray and notifications
        ["Заряд мыши и геймпада у часов"] = "Mouse and gamepad battery by the clock", ["Геймпад"] = "Gamepad", ["заряжается"] = "charging", ["Заряд"] = "Battery", ["Свой цвет"] = "Custom color", ["Подсветка меняется сразу"] = "The lighting changes as you drag", ["Открыть остров"] = "Open island", ["Скрыть / показать остров"] = "Hide / show island", ["Вернуть вид Windows"] = "Restore Windows look", ["Выход"] = "Exit",
        ["Прошлый запуск завершился сбоем. Вид Windows восстановлен."] = "The previous run crashed. The Windows look has been restored.",
        ["Вид Windows восстановлен."] = "The Windows look has been restored.",
    };
}
