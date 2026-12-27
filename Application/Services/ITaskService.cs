using AssistantApp.Domain.Models;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Threading.Tasks;

namespace AssistantApp.Application.Services
{
    public interface ITaskService
    {
        ObservableCollection<TaskItem> Tasks { get; }
        TaskItem? SelectedTask { get; set; }
        string TaskAnswer { get; set; }
        bool HasPendingQuestion { get; }
        bool CanAnswerTask { get; }

        // Словарь для ожидающих вопросов от CognitiveAgent
        Dictionary<string, TaskCompletionSource<string>> PendingQuestions { get; }

        Task AnswerTaskAsync(string? replyToChatId = null);
        Task CancelTaskAsync();
        void ClearCompletedTasks();
        void AddTask(TaskItem task);
        void RemoveTask(TaskItem task);
        TaskItem? GetPausedTask();
    }
}