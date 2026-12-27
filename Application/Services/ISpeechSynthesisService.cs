using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace AssistantApp.Application.Services
{
    public interface ISpeechSynthesisService
    {
        event Action SpeechStarted;
        event Action SpeechStopped;
        Task<byte[]> SynthesizeAsync(string text, string? voiceName = null, CancellationToken cancellationToken = default);
        Task<IReadOnlyList<string>> GetAvailableVoicesAsync(CancellationToken cancellationToken = default);
    }
}