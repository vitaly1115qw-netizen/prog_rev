// ============================================================
//  Файл: IManagedService.cs
//  Пространство имён: AssistantApp.Application.Services
//  Описание: Интерфейс для сервисов с управляемым жизненным циклом.
//  Позволяет централизованно запускать и останавливать фоновые процессы.
// ============================================================

using System;
using System.Threading;
using System.Threading.Tasks;

namespace AssistantApp.Application.Services
{
    /// <summary>
    /// Сервис, который имеет управляемый жизненный цикл: может быть запущен и остановлен.
    /// Реализует IAsyncDisposable для корректного освобождения ресурсов.
    /// </summary>
    public interface IManagedService : IAsyncDisposable
    {
        /// <summary>
        /// Запускает сервис. Выполняет все необходимые инициализации и запускает фоновые задачи.
        /// </summary>
        /// <param name="cancellationToken">Токен для отмены операции запуска (не для фоновых задач).</param>
        Task StartAsync(CancellationToken cancellationToken = default);

        /// <summary>
        /// Останавливает сервис: отменяет все фоновые задачи и освобождает ресурсы.
        /// </summary>
        Task StopAsync();

        /// <summary>
        /// Указывает, запущен ли сервис в данный момент.
        /// </summary>
        bool IsRunning { get; }
    }
}