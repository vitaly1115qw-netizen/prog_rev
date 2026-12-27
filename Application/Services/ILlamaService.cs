// ============================================================
//  Файл: ILlamaService.cs
//  Пространство имён: AssistantApp.Application.Services
//  Описание: Интерфейс LLM-сервиса.
//
//  ИЗМЕНЕНИЯ (Этап 6 — полный рефакторинг):
//  ─────────────────────────────────────────────────────────
//  1. ВО ВСЕ методы генерации добавлен параметр operationName.
//
//     ЗАЧЕМ: сервис должен уметь отличить критическую фоновую
//     работу (эволюция личности, сон, рефлексия) от обычной.
//     Раньше этой информации не было — и пользовательский
//     запрос прерывал Identity-эволюцию на 8-м токене, оставляя
//     полусгенерированный JSON, который потом не парсился.
//
//     operationName — короткое человекочитаемое имя операции,
//     например "IdentityEvolution.EvolveAsync" или
//     "Cortex.DeepReflect". По нему сервис решает, можно ли
//     прервать генерацию.
//
//  2. Добавлено свойство IsCriticalOperationActive.
//
//     ЗАЧЕМ: фоновые петли (CognitiveScheduler) могут проверять —
//     идёт ли сейчас критическая работа. Если да, они ждут, а
//     не запускают новую фазу.
//
//  3. Добавлено свойство ActiveOperationName.
//
//     ЗАЧЕМ: для диагностики в UI и логах — видно, чем занята
//     LLM прямо сейчас.
//
//  ОБРАТНАЯ СОВМЕСТИМОСТЬ:
//  ─────────────────────────────────────────────────────────
//  operationName имеет значение по умолчанию "" (пусто).
//  Если не передали — операция считается обычной пользовательской,
//  её можно прерывать. Все старые вызовы компилируются без правок.
// ============================================================

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace AssistantApp.Application.Services
{
    /// <summary>
    /// Приоритет запроса к LLM.
    /// Меньшее числовое значение = выше приоритет.
    ///
    /// Логика:
    ///   • UserRequest  — пользовательский запрос (голос/текст).
    ///                    Выполняется первым. НЕ прерывается.
    ///   • SystemCritical — системная операция повышенной важности.
    ///                    Обгоняет фон, уступает пользователю.
    ///   • Background — фоновые когнитивные процессы. Могут быть
    ///                    прерваны пользовательским запросом, ЕСЛИ
    ///                    операция помечена как прерываемая.
    ///
    /// ВАЖНО ПРО ПОРЯДОК ПАРАМЕТРОВ:
    /// В сигнатурах методов CancellationToken стоит ПЕРЕД
    /// LlmPriority. Это позволяет старым вызовам
    /// (prompt, maxTokens, useHistory, ct) компилироваться
    /// без изменений. Приоритет передаётся именованным
    /// аргументом: priority: LlmPriority.Background.
    /// </summary>
    public enum LlmPriority
    {
        /// <summary>
        /// Запрос от пользователя (голос или текст).
        /// Сюда относятся: классификация намерения, планирование,
        /// ответ, внутренний диалог по прямому запросу.
        /// Выполняется первым. Никогда не прерывается.
        /// </summary>
        UserRequest = 0,

        /// <summary>
        /// Системный запрос повышенной важности.
        /// Зарезервировано для критичных операций, которые должны
        /// обгонять фон, но уступать пользователю.
        /// </summary>
        SystemCritical = 1,

        /// <summary>
        /// Фоновые когнитивные процессы: рефлексия, генерация целей,
        /// анализ паттернов, интернет-исследования, генерация
        /// обучающих примеров.
        ///
        /// Могут быть прерваны пользовательским запросом, ЕСЛИ
        /// operationName не помечен как критический.
        ///
        /// Критические фоновые операции (Dream, Identity, Reflection,
        /// Goals, InnerDialog) НЕ прерываются, даже если пользователь
        /// активен — иначе целостный JSON будет испорчен.
        /// </summary>
        Background = 2
    }

    /// <summary>
    /// LLM-сервис. Единая точка входа для всех обращений к модели.
    /// Потокобезопасен, поддерживает приоритетную очередь.
    /// </summary>
    public interface ILlamaService : IDisposable
    {
        // ============================================================
        //  СОСТОЯНИЕ
        // ============================================================

        /// <summary>
        /// Готова ли LLM к работе: веса загружены, прогрев прошёл.
        /// Возвращает false и во время fail-mode (пауза после
        /// серии ошибок).
        /// </summary>
        bool IsReady { get; }

        /// <summary>
        /// П-59: текущий размер контекстного окна LLM в токенах
        /// (после RAM-адаптации при загрузке весов). 0 — веса
        /// ещё не загружены. Промпты подстраивают свой бюджет
        /// под реальное окно: при Context=2048 статический
        /// промпт 7500 символов гарантированно резался в
        /// EnsurePromptFitsContext с потерей середины.
        /// </summary>
        int CurrentContextSize { get; }

        /// <summary>
        /// True, если в очереди или в работе есть пользовательский
        /// запрос (LlmPriority.UserRequest).
        ///
        /// Фоновые циклы (CognitiveScheduler) проверяют это свойство
        /// перед запуском новой фазы — чтобы не отнимать ресурсы
        /// у пользователя.
        /// </summary>
        bool IsUserRequestActive { get; }

        /// <summary>
        /// True, если прямо сейчас выполняется критическая фоновая
        /// операция (Identity, Dream, Reflection, Goals, InnerDialog).
        ///
        /// Пользовательские запросы ЖДУТ её завершения, а не
        /// прерывают. Это гарантирует, что критический JSON
        /// (эволюция личности, сон) будет целостным.
        ///
        /// Свойство обновляется воркером очереди.
        /// </summary>
        bool IsCriticalOperationActive { get; }

        /// <summary>
        /// Имя операции, которая выполняется прямо сейчас.
        /// Пустая строка, если очередь пуста.
        ///
        /// Для логов и UI.
        /// </summary>
        string ActiveOperationName { get; }

        /// <summary>
        /// Количество запросов, ожидающих в очереди.
        /// Для наблюдаемости.
        /// </summary>
        int PendingRequestCount { get; }

        // ============================================================
        //  ОСНОВНЫЕ МЕТОДЫ ГЕНЕРАЦИИ
        // ============================================================

        /// <summary>
        /// Обычная текстовая генерация.
        ///
        /// ПОРЯДОК ПАРАМЕТРОВ:
        ///   prompt, maxTokens, useHistory, cancellationToken,
        ///   priority, operationName.
        ///
        /// operationName используется сервисом для определения,
        /// можно ли прервать эту генерацию. Если имя начинается с
        /// одного из известных критических префиксов
        /// ("IdentityEvolution", "Cortex.DeepReflect", "DreamPhase",
        /// "GoalManager", "Cortex.InnerDialog"), операция помечается
        /// как критическая и не прерывается.
        ///
        /// Пустое operationName → операция обычная, прерывается
        /// по пользовательскому запросу.
        /// </summary>
        Task<string> GenerateResponseAsync(
            string prompt,
            int maxTokens = 100,
            bool useHistory = false,
            CancellationToken cancellationToken = default,
            LlmPriority priority = LlmPriority.UserRequest,
            string operationName = "");

        /// <summary>
        /// Потоковая генерация.
        /// </summary>
        IAsyncEnumerable<string> StreamResponseAsync(
            string prompt,
            int maxTokens = 200,
            bool useHistory = false,
            CancellationToken cancellationToken = default,
            LlmPriority priority = LlmPriority.UserRequest,
            string operationName = "");

        /// <summary>
        /// Генерация с произвольной GBNF-грамматикой.
        /// </summary>
        Task<string> GenerateWithGrammarAsync(
            string prompt,
            string grammarGbnf,
            string rootRule = "root",
            int maxTokens = 500,
            CancellationToken cancellationToken = default,
            LlmPriority priority = LlmPriority.UserRequest,
            string operationName = "");

        // ============================================================
        //  СПЕЦИАЛИЗИРОВАННЫЕ МЕТОДЫ
        // ============================================================

        Task<(string requestType, string? documentType)> ClassifyAndExtractDocumentTypeAsync(
            string userMsg,
            string chatHistory,
            CancellationToken cancellationToken = default,
            LlmPriority priority = LlmPriority.UserRequest);

        Task<(List<string>? questions, string? plan)> GenerateQuestionsOrPlanAsync(
            string userMsg,
            string? documentType,
            Dictionary<string, string> projectContext,
            string chatHistory,
            CancellationToken cancellationToken = default,
            LlmPriority priority = LlmPriority.UserRequest);

        Task<string> BuildPlanFromAnswersAsync(
            string userMsg,
            Dictionary<string, string> answers,
            Dictionary<string, string> projectContext,
            string chatHistory,
            CancellationToken cancellationToken = default,
            LlmPriority priority = LlmPriority.UserRequest);

        Task<string> GeneratePlanJsonAsync(
            string userMsg,
            string? documentType,
            Dictionary<string, string> projectContext,
            string chatHistory,
            CancellationToken cancellationToken = default,
            LlmPriority priority = LlmPriority.UserRequest);

        // ============================================================
        //  ИСТОРИЯ И ЗАГРУЗКА
        // ============================================================

        void AddToHistory(string user, string assistant);
        Task LoadModelAsync(CancellationToken cancellationToken = default);
    }
}