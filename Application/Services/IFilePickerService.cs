// ============================================================
//  Файл: IFilePickerService.cs
//  Пространство имён: AssistantApp.Application.Services
//  Описание: Абстракция «показать системный диалог выбора файла».
//
//  ЗАЧЕМ:
//  ─────────────────────────────────────────────────────────
//  Команды инфраструктуры (DocumentAnalysisCommand, Excel/Word
//  и т.п.) должны уметь открывать файловый диалог, но не должны
//  знать про Avalonia и StorageProvider — это Presentation.
//
//  Раньше DocumentAnalysisCommand.OpenFilePicker делал:
//    Dispatcher.UIThread.InvokeAsync(...).GetAwaiter().GetResult()
//  Если команда вызывалась ИЗ UI-потока — это ДЕДЛОК: UI-поток
//  блокировался на своём же задании.
//
//  Теперь:
//    • Интерфейс объявлен здесь (Application layer).
//    • Реализация (AvaloniaFilePickerService) — в Presentation.
//    • Команда инжектит IFilePickerService и вызывает
//      await ShowOpenFileDialogAsync(...) без всяких .Result.
// ============================================================

using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace AssistantApp.Application.Services
{
    /// <summary>
    /// Один выбранный файл: локальный путь + имя.
    /// </summary>
    public class PickedFile
    {
        /// <summary>Локальный абсолютный путь. Пустая строка, если недоступен.</summary>
        public string LocalPath { get; set; } = "";

        /// <summary>Отображаемое имя (для UI).</summary>
        public string DisplayName { get; set; } = "";
    }

    /// <summary>
    /// Абстрактный сервис выбора файла/папки.
    /// Реализация — в Presentation и регистрируется в DI.
    /// </summary>
    public interface IFilePickerService
    {
        /// <summary>
        /// Показать диалог выбора одного файла.
        /// Возвращает null, если пользователь отменил.
        /// </summary>
        /// <param name="title">Заголовок окна диалога.</param>
        /// <param name="patterns">Маски для фильтра, например ["*.pdf", "*.docx"].</param>
        /// <param name="ct">Токен отмены.</param>
        Task<PickedFile?> ShowOpenFileDialogAsync(
            string title,
            IReadOnlyList<string>? patterns,
            CancellationToken ct = default);

        /// <summary>
        /// Показать диалог выбора одной папки.
        /// Возвращает null, если пользователь отменил.
        /// </summary>
        Task<string?> ShowOpenFolderDialogAsync(
            string title,
            CancellationToken ct = default);

        /// <summary>
        /// Показать диалог сохранения файла.
        /// </summary>
        Task<string?> ShowSaveFileDialogAsync(
            string title,
            string suggestedFileName,
            string defaultExtension,
            IReadOnlyList<string>? patterns,
            CancellationToken ct = default);
    }
}