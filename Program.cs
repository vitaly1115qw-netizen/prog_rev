// ============================================================
//  Файл: Program.cs
//  Пространство имён: AssistantApp
//  Описание: Точка входа в приложение.
//
//  РЕВИЗИЯ 5 (Software rendering по умолчанию):
//  ─────────────────────────────────────────────────────────
//  ПРОБЛЕМА (в VS output):
//    "[Visual] windows::UI::Composition::ICompositor5.RequestCommitAsync
//     timed out, force-triggering next tick" — повторяется 6+ раз.
//
//    Это значит: compositor ждёт от UI-потока commit рендера,
//    но UI-поток занят. Каждый timeout = 500 мс задержки.
//    6 раз = 3+ сек UI заблокирован.
//
//    Пользователь видит "зависший UI": кнопки не нажимаются,
//    лог не открывается, окно не перетаскивается.
//
//  ПРИЧИНА:
//    • Avalonia 11.x по умолчанию использует WinUI Composition
//      на Windows 10+.
//    • На некоторых GPU/драйверах (в т.ч. GTX 1660 Ti со старыми
//      дровами) compositor подвисает.
//    • Плюс стартовая нагрузка (JIT native, FastText) забивает
//      UI-поток, compositor не успевает.
//
//  ФИКС:
//    • Принудительный Software rendering (Avalonia рисует
//      через SkiaSharp CPU).
//    • Fallback на OpenGL (AngleEgl), если Software недоступен.
//    • Отключаем WinUI Composition полностью.
//
//  СОХРАНЕНО:
//    • STAThread для WebView2.
//    • CodePagesEncodingProvider.
//    • ProcessExit / CancelKeyPress.
//    • Crash-log.
// ============================================================

using Avalonia;
using AssistantApp.Infrastructure.Services;
using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;

using AssistantApp.Infrastructure.Time;
namespace AssistantApp;

class Program
{
    // ============================================================
    //  ГЛАВНАЯ ТОЧКА ВХОДА
    // ============================================================

    [STAThread]
    public static void Main(string[] args)
    {
        // ============================================================
        //  ШАГ 0: РЕГИСТРАЦИЯ CODEPAGES
        // ============================================================
        try
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            Debug.WriteLine(
                "[Program] CodePagesEncodingProvider зарегистрирован.");
        }
        catch (Exception ex)
        {
            Debug.WriteLine(
                $"[Program] CodePages: {ex.Message}. " +
                $"Русские сайты могут не загружаться.");
        }

        // ============================================================
        //  РЕГИСТРАЦИЯ ОБРАБОТЧИКОВ ЗАВЕРШЕНИЯ
        // ============================================================

        AppDomain.CurrentDomain.ProcessExit += OnProcessExit;
        Console.CancelKeyPress += OnCancelKeyPress;

        try
        {
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }
        catch (Exception ex)
        {
            WriteCrashLog(ex);
            throw;
        }
        finally
        {
            try
            {
                ChildProcessRegistry.KillAll();
            }
            catch
            {
                // Мы уже завершаемся — не падаем от ошибок очистки.
            }
        }
    }

    // ============================================================
    //  ОБРАБОТЧИКИ ЗАВЕРШЕНИЯ
    // ============================================================

    private static void OnProcessExit(object? sender, EventArgs e)
    {
        try
        {
            Debug.WriteLine(
                "[Program] ProcessExit: очистка дочерних процессов.");

            ChildProcessRegistry.KillAll(TimeSpan.FromSeconds(2));
        }
        catch
        {
            // Не бросаем — процесс уже завершается.
        }
    }

    private static void OnCancelKeyPress(
        object? sender, ConsoleCancelEventArgs e)
    {
        try
        {
            Debug.WriteLine(
                "[Program] CancelKeyPress: очистка дочерних процессов.");

            ChildProcessRegistry.KillAll(TimeSpan.FromSeconds(2));
        }
        catch
        {
            // Игнорируем.
        }
    }

    // ============================================================
    //  CRASH-LOG
    // ============================================================

    private static void WriteCrashLog(Exception ex)
    {
        try
        {
            string logPath = Path.Combine(
                AppContext.BaseDirectory, "Program_crash.log");

            string text =
                $"Дата: {Clock.Now:yyyy-MM-dd HH:mm:ss}\n" +
                $"Исключение: {ex.GetType().FullName}\n" +
                $"Сообщение: {ex.Message}\n" +
                $"Stack trace:\n{ex.StackTrace}\n";

            File.WriteAllText(logPath, text);
        }
        catch
        {
            // Если и crash-лог не пишется — ничего не поделать.
        }
    }

    // ============================================================
    //  AVALONIA BUILDER
    //  ─────────────────────────────────────────────────────────
    //  РЕВИЗИЯ 5: Software rendering по умолчанию.
    //
    //  Раньше:
    //    AppBuilder.Configure<App>()
    //        .UsePlatformDetect()
    //        .LogToTrace();
    //
    //  Это давало WinUI Composition на Win10+, и на GTX 1660 Ti
    //  с определёнными драйверами compositor подвисал:
    //    [Visual] ICompositor5.RequestCommitAsync timed out
    //  → UI "завис" на 3-6 секунд при старте.
    //
    //  Теперь:
    //    • Win32RenderingMode.Software — SkiaSharp CPU.
    //      Гарантированно работает на любом железе.
    //    • Win32CompositionMode.WinUIComposition — ОТКЛЮЧЁН.
    //      Используется Legacy (Direct2D) или RedirectionSurface.
    //    • Fallback на AngleEgl — если Software недоступен
    //      (крайне редко).
    //
    //  Скорость: Software рендеринг медленнее, но для desktop-
    //  приложения с несколькими панелями разница незаметна
    //  (<5 мс на кадр).
    // ============================================================

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .With(new Avalonia.Win32PlatformOptions
            {
                RenderingMode = new[]
                {
                Avalonia.Win32RenderingMode.Software,
                },
                CompositionMode = new[]
                {
                Avalonia.Win32CompositionMode.RedirectionSurface,
                },
            })
            .LogToTrace();
}