// ============================================================
//  Файл: ISettingsService.cs
//  Пространство имён: AssistantApp.Application.Services
//  Описание: Сервис настроек. ОДНА модель AppSettings.
// ============================================================

using AssistantApp.Domain.Models;

namespace AssistantApp.Application.Services
{
    public interface ISettingsService
    {
        /// <summary>
        /// Загрузить настройки. Если settings.json отсутствует,
        /// возвращает дефолтные AppSettings (объединённые с
        /// appsettings.json).
        /// </summary>
        AppSettings Load();

        /// <summary>
        /// Сохранить настройки в settings.json.
        /// </summary>
        void Save(AppSettings settings);

        /// <summary>
        /// Сбросить к дефолтам (удалить settings.json).
        /// </summary>
        void ResetToDefaults();
    }
}