// ============================================================
//  Файл: AvaloniaFilePickerService.cs
//  Пространство имён: AssistantApp.Presentation.Services
//  Описание: Реализация IFilePickerService через Avalonia
//  StorageProvider.
//
//  ВАЖНО:
//  ─────────────────────────────────────────────────────────
//  Все методы возвращают Task и НЕ блокируют UI-поток.
//  Метод обязательно проверяет: если вызван из UI-потока —
//  просто await, без Invoke. Если из фонового — InvokeAsync.
//  Никаких .GetAwaiter().GetResult() — это причина дедлока.
// ============================================================

using AssistantApp.Application.Services;
using AssistantApp.Infrastructure.Services;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace AssistantApp.Presentation.Services
{
    /// <summary>
    /// Провайдер диалогов выбора файлов через Avalonia.
    /// </summary>
    public class AvaloniaFilePickerService : IFilePickerService
    {
        // ============================================================
        //  ЗАВИСИМОСТИ
        // ============================================================

        private readonly LogService _log;

        // ============================================================
        //  КОНСТРУКТОР
        // ============================================================

        public AvaloniaFilePickerService(LogService log)
        {
            _log = log ?? throw new ArgumentNullException(nameof(log));
        }

        // ============================================================
        //  ПОЛУЧЕНИЕ ГЛАВНОГО ОКНА
        // ============================================================

        private static Window? GetOwnerWindow()
        {
            try
            {
                var lifetime = global::Avalonia.Application.Current
                    ?.ApplicationLifetime;

                if (lifetime is
                    global::Avalonia.Controls.ApplicationLifetimes
                        .IClassicDesktopStyleApplicationLifetime desktop)
                {
                    if (desktop.MainWindow != null)
                        return desktop.MainWindow;

                    return desktop.Windows?.FirstOrDefault();
                }
            }
            catch (Exception _silentEx) { AssistantApp.Infrastructure.Services.LogService.Instance.Log(AssistantApp.Infrastructure.Services.LogLevel.Debug, $"SilentCatch AvaloniaFilePickerService.cs:L69 {_silentEx.GetType().Name}: {_silentEx.Message}"); }
            return null;
        }

        // ============================================================
        //  ВЫПОЛНЕНИЕ НА UI-ПОТОКЕ БЕЗ БЛОКИРОВКИ
        // ============================================================

        /// <summary>
        /// Гарантирует, что действие выполняется на UI-потоке,
        /// и возвращает результат через await. НЕ блокирует.
        /// </summary>
        private static async Task<T> RunOnUiThreadAsync<T>(
            Func<Task<T>> action)
        {
            if (Dispatcher.UIThread.CheckAccess())
            {
                // Уже на UI-потоке — просто await.
                return await action().ConfigureAwait(true);
            }
            else
            {
                // Из фонового потока — InvokeAsync и ждём Task'у.
                return await Dispatcher.UIThread
                    .InvokeAsync(action)
                    .ConfigureAwait(false);
            }
        }

        // ============================================================
        //  OPEN FILE
        // ============================================================

        public Task<PickedFile?> ShowOpenFileDialogAsync(
            string title,
            IReadOnlyList<string>? patterns,
            CancellationToken ct = default)
        {
            return RunOnUiThreadAsync(async () =>
            {
                ct.ThrowIfCancellationRequested();

                var owner = GetOwnerWindow();
                if (owner == null)
                {
                    _log.Log(LogLevel.Warning,
                        "[FilePicker] Главное окно не найдено.");
                    return null;
                }

                var filters = BuildFilters(patterns);

                var options = new FilePickerOpenOptions
                {
                    Title = string.IsNullOrWhiteSpace(title)
                        ? "Выберите файл"
                        : title,
                    AllowMultiple = false,
                    FileTypeFilter = filters,
                };

                var files = await owner.StorageProvider
                    .OpenFilePickerAsync(options)
                    .ConfigureAwait(true);

                if (files == null || files.Count == 0)
                {
                    _log.Log(LogLevel.Debug,
                        "[FilePicker] Пользователь отменил выбор.");
                    return null;
                }

                var file = files[0];
                string path = "";
                try
                {
                    path = file.TryGetLocalPath() ?? "";
                }
                catch (Exception _silentEx) { AssistantApp.Infrastructure.Services.LogService.Instance.Log(AssistantApp.Infrastructure.Services.LogLevel.Debug, $"SilentCatch AvaloniaFilePickerService.cs:L147 {_silentEx.GetType().Name}: {_silentEx.Message}"); }

                var result = new PickedFile
                {
                    LocalPath = path,
                    DisplayName = file.Name ?? "",
                };

                _log.Log(LogLevel.Info,
                    $"[FilePicker] Выбран файл: \"{result.DisplayName}\" " +
                    $"({(string.IsNullOrEmpty(path) ? "не локальный" : path)}).");

                return result;
            });
        }

        // ============================================================
        //  OPEN FOLDER
        // ============================================================

        public Task<string?> ShowOpenFolderDialogAsync(
            string title,
            CancellationToken ct = default)
        {
            return RunOnUiThreadAsync(async () =>
            {
                ct.ThrowIfCancellationRequested();

                var owner = GetOwnerWindow();
                if (owner == null)
                {
                    _log.Log(LogLevel.Warning,
                        "[FilePicker] Главное окно не найдено.");
                    return null;
                }

                var options = new FolderPickerOpenOptions
                {
                    Title = string.IsNullOrWhiteSpace(title)
                        ? "Выберите папку"
                        : title,
                    AllowMultiple = false,
                };

                var folders = await owner.StorageProvider
                    .OpenFolderPickerAsync(options)
                    .ConfigureAwait(true);

                if (folders == null || folders.Count == 0)
                {
                    _log.Log(LogLevel.Debug,
                        "[FilePicker] Пользователь отменил выбор папки.");
                    return null;
                }

                string path = "";
                try
                {
                    path = folders[0].TryGetLocalPath() ?? "";
                }
                catch (Exception _silentEx) { AssistantApp.Infrastructure.Services.LogService.Instance.Log(AssistantApp.Infrastructure.Services.LogLevel.Debug, $"SilentCatch AvaloniaFilePickerService.cs:L207 {_silentEx.GetType().Name}: {_silentEx.Message}"); }

                _log.Log(LogLevel.Info,
                    $"[FilePicker] Выбрана папка: {path}");

                return path;
            });
        }

        // ============================================================
        //  SAVE FILE
        // ============================================================

        public Task<string?> ShowSaveFileDialogAsync(
            string title,
            string suggestedFileName,
            string defaultExtension,
            IReadOnlyList<string>? patterns,
            CancellationToken ct = default)
        {
            return RunOnUiThreadAsync(async () =>
            {
                ct.ThrowIfCancellationRequested();

                var owner = GetOwnerWindow();
                if (owner == null)
                {
                    _log.Log(LogLevel.Warning,
                        "[FilePicker] Главное окно не найдено.");
                    return null;
                }

                var filters = BuildFilters(patterns);

                var options = new FilePickerSaveOptions
                {
                    Title = string.IsNullOrWhiteSpace(title)
                        ? "Сохранить файл"
                        : title,
                    SuggestedFileName = suggestedFileName,
                    DefaultExtension = defaultExtension,
                    FileTypeChoices = filters,
                };

                var file = await owner.StorageProvider
                    .SaveFilePickerAsync(options)
                    .ConfigureAwait(true);

                if (file == null)
                {
                    _log.Log(LogLevel.Debug,
                        "[FilePicker] Сохранение отменено.");
                    return null;
                }

                string path = "";
                try
                {
                    path = file.TryGetLocalPath() ?? "";
                }
                catch (Exception _silentEx) { AssistantApp.Infrastructure.Services.LogService.Instance.Log(AssistantApp.Infrastructure.Services.LogLevel.Debug, $"SilentCatch AvaloniaFilePickerService.cs:L267 {_silentEx.GetType().Name}: {_silentEx.Message}"); }

                _log.Log(LogLevel.Info,
                    $"[FilePicker] Сохранение в: {path}");

                return path;
            });
        }

        // ============================================================
        //  УТИЛИТЫ
        // ============================================================

        private static IReadOnlyList<FilePickerFileType> BuildFilters(
            IReadOnlyList<string>? patterns)
        {
            var filters = new List<FilePickerFileType>();

            if (patterns != null && patterns.Count > 0)
            {
                string label = patterns.Count == 1
                    ? patterns[0]
                    : $"Файлы ({string.Join(", ", patterns.Take(3))})";
                filters.Add(new FilePickerFileType(label)
                {
                    Patterns = patterns.ToArray(),
                });
            }
            else
            {
                filters.Add(new FilePickerFileType("Документы (PDF, Word, Excel)")
                {
                    Patterns = new[] { "*.pdf", "*.docx", "*.xlsx" },
                });
            }

            // Универсальный «все файлы» на случай, если фильтр не совпал.
            filters.Add(new FilePickerFileType("Все файлы")
            {
                Patterns = new[] { "*" },
            });

            return filters;
        }
    }
}