// ============================================================
//  Файл: IPlanner.cs
//  Пространство имён: AssistantApp.Application.Services
//  Описание: Интерфейс планировщика разума.
//
//  Планировщик отвечает ТОЛЬКО за построение плана.
//  Выполнение плана — задача Cortex через WorkSession.
//
//  ИЗМЕНЕНИЯ:
//  ─────────────────────────────────────────────────────────
//  • Добавлен параметр contextHint — опциональная подсказка
//    для LLM. Используется при продолжении задач, чтобы
//    LLM знала про открытое окно и не предлагала
//    run_program заново.
// ============================================================

using AssistantApp.Domain.Models;
using System.Threading;
using System.Threading.Tasks;

namespace AssistantApp.Application.Services
{
    /// <summary>
    /// Планировщик действий разума. Строит план выполнения задачи.
    /// </summary>
    public interface IPlanner
    {
        /// <summary>
        /// Строит план действий по запросу пользователя.
        /// </summary>
        /// <param name="userQuery">Запрос пользователя.</param>
        /// <param name="context">Диалоговый контекст.</param>
        /// <param name="contextHint">
        /// Опциональная подсказка для LLM. Вставляется в промпт
        /// перед контекстом проекта. Используется Cortex при
        /// продолжении задачи — там описывается открытое окно,
        /// уже выполненные шаги и правила продолжения.
        /// Может быть null или пустой строкой.
        /// </param>
        /// <param name="cancellationToken">Токен отмены.</param>
        Task<PlannerResult> PlanAsync(
            string userQuery,
            DialogContext context,
            string? contextHint = null,
            CancellationToken cancellationToken = default);
    }
}