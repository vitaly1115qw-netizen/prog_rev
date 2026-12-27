// ============================================================
//  Файл: IAiService.cs
//  Пространство имён: AssistantApp.Application.Services
//  Описание: Координатор опыта и обучения нейронов разума.
//
//  РЕВИЗИЯ 5 (удалён legacy ReplayBuffer):
//  ─────────────────────────────────────────────────────────
//  УДАЛЕНО из интерфейса:
//    • AddExperience — ReplayBuffer удалён, всё идёт
//      через MindEpisodeStore → NeuronNetwork.
//    • AddDetailedExperience — обёртка над AddExperience.
//    • GetReplayBuffer — метод доступа к удалённому буферу.
//    • TrainFromReplayBufferAsync — обёртка над TrainStepAsync.
//    • TrainFromReplayBufferWithCriticAsync — обёртка над
//      TrainStepAsync (Critic удалён ранее).
//
//  ОСТАВЛЕНО:
//    • InitializeAsync — загрузка состояния + seed + rebuild.
//    • TrainStepAsync — шаг обучения на свежих эпизодах.
//    • GenerateSyntheticEpisodesAsync — генерация синтетики.
//    • DetectKnowledgeGapsAsync / FillKnowledgeGapAsync.
//    • SaveModelsAsync / LoadModelsAsync — персистентность
//      нейросети (brain.json).
//    • SaveStateAsync / LoadStateAsync — общее состояние
//      (сейчас no-op, оставлено для совместимости).
//    • StartBackgroundTraining / StopBackgroundTraining.
//    • NeuronCount / MaturityLevel / AntiPatternReinforcements.
// ============================================================

using AssistantApp.Domain.Models;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace AssistantApp.Application.Services
{
    /// <summary>
    /// Координатор опыта и обучения нейронов.
    ///
    /// ВАЖНО: с ревизии 5 весь опыт хранится в NeuronNetwork
    /// (через MindEpisodeStore). ReplayBuffer удалён.
    /// </summary>
    public interface IAiService : IDisposable
    {
        // ============================================================
        //  ИНИЦИАЛИЗАЦИЯ
        // ============================================================

        /// <summary>
        /// Загружает brain.json, делает seed эпизодов (если пусто),
        /// восстанавливает нейроны из эпизодов.
        /// </summary>
        Task InitializeAsync(CancellationToken ct = default);

        // ============================================================
        //  ОБУЧЕНИЕ
        // ============================================================

        /// <summary>
        /// Один шаг обучения: ingest свежих эпизодов в NeuronNetwork,
        /// TrainBatch, авто-рост команд, авто-обучение доменов,
        /// reinforcement anti-pattern.
        /// </summary>
        Task TrainStepAsync(CancellationToken ct = default);

        // ============================================================
        //  СИНТЕТИКА
        // ============================================================

        /// <summary>
        /// Генерация синтетических эпизодов через LLM.
        /// Используется для обучения при недостатке опыта.
        /// </summary>
        Task<List<MindEpisode>> GenerateSyntheticEpisodesAsync(
            int count, CancellationToken ct = default);

        // ============================================================
        //  ПРОБЕЛЫ В ЗНАНИЯХ
        // ============================================================

        /// <summary>
        /// Поиск пробелов (отсутствие материалов, работ, норм и т.д.).
        /// </summary>
        Task<List<string>> DetectKnowledgeGapsAsync(
            CancellationToken ct = default);

        /// <summary>
        /// Попытка заполнить пробел (через интернет, LLM).
        /// </summary>
        Task FillKnowledgeGapAsync(
            string gap, CancellationToken ct = default);

        // ============================================================
        //  ПЕРСИСТЕНТНОСТЬ
        // ============================================================

        /// <summary>Сохранить нейросеть (brain.json).</summary>
        Task SaveModelsAsync(
            string directory, CancellationToken ct = default);

        /// <summary>Загрузить нейросеть (brain.json).</summary>
        Task LoadModelsAsync(
            string directory, CancellationToken ct = default);

        /// <summary>
        /// Сохранить общее состояние (настройки + нейросеть).
        /// </summary>
        Task SaveStateAsync(
            string projectRoot = null, CancellationToken ct = default);

        /// <summary>Загрузить общее состояние.</summary>
        Task LoadStateAsync(
            string projectRoot = null, CancellationToken ct = default);

        // ============================================================
        //  ФОНОВОЕ ОБУЧЕНИЕ
        // ============================================================

        /// <summary>
        /// Запустить фоновый цикл обучения.
        /// Интервал адаптивный: 1 мин → 2 мин → базовый.
        /// </summary>
        void StartBackgroundTraining(TimeSpan interval);

        /// <summary>Остановить фоновый цикл.</summary>
        void StopBackgroundTraining();

        // ============================================================
        //  МЕТРИКИ
        // ============================================================

        /// <summary>Общее число нейронов.</summary>
        int NeuronCount { get; }

        /// <summary>Уровень зрелости сети (0..1).</summary>
        float MaturityLevel { get; }

        /// <summary>
        /// Сколько раз anti-pattern reinforcement сработал.
        /// Показывает, «учится ли разум осторожности».
        /// </summary>
        long AntiPatternReinforcements { get; }
    }
}