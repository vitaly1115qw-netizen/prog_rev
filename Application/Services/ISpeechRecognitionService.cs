using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace AssistantApp.Application.Services
{
    public interface ISpeechRecognitionService
    {
        Task<string> RecognizeAsync(byte[] audioData, string? language = null, CancellationToken cancellationToken = default);
        IAsyncEnumerable<string> StartContinuousRecognitionAsync(CancellationToken cancellationToken = default);

        /// <summary>
        /// Включает/выключает приглушение распознавания (игнорирование аудио).
        /// Используется для предотвращения эха во время синтеза речи.
        /// </summary>
        void SetMute(bool mute);
    }
}