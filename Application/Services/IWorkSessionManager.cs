// ============================================================
//  Файл: IWorkSessionManager.cs
//  Описание: Менеджер рабочих сессий.
//
//  ИЗМЕНЕНИЯ:
//    • Добавлено событие OnSessionClosed — команды
//      (Excel, Word, AutoCAD) освобождают свои ресурсы
//      при завершении сессии.
// ============================================================

using AssistantApp.Domain.Models;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace AssistantApp.Application.Services
{
    public interface IWorkSessionManager
    {
        DateTime LastUserActivity { get; }
        bool HasPendingQuestion { get; }

        /// <summary>
        /// Событие: сессия закрыта (Completed/Cancelled/Failed).
        /// Параметр — sessionId.
        /// </summary>
        event Action<string>? OnSessionClosed;

        void TouchUserActivity();

        Task<WorkSession> CreateSessionAsync(
            string kind,
            string originalQuery,
            string? targetTitle = null,
            CancellationToken cancellationToken = default);

        WorkSession? GetActiveSession();
        WorkSession? GetSession(string id);
        IReadOnlyList<WorkSession> GetOpenSessions();

        Task ActivateSessionAsync(string sessionId,
            CancellationToken cancellationToken = default);

        Task PauseSessionAsync(string sessionId,
            CancellationToken cancellationToken = default);

        Task MarkAwaitingUserAsync(string sessionId, string question,
            string? variableKey,
            CancellationToken cancellationToken = default);

        Task CompleteSessionAsync(string sessionId,
            CancellationToken cancellationToken = default);

        Task CancelSessionAsync(string sessionId,
            CancellationToken cancellationToken = default);

        Task FailSessionAsync(string sessionId, string reason,
            CancellationToken cancellationToken = default);

        string BuildSessionsContext();

        Task CleanupOldSessionsAsync(TimeSpan maxAge,
            CancellationToken cancellationToken = default);
    }
}