using System;
using System.Threading;
using System.Threading.Tasks;

namespace AssistantApp.Application.Services
{
    public interface ICameraService : IDisposable
    {
        bool IsActive { get; }
        string Status { get; set; }
        string LastCapturedText { get; set; }

        event Action<byte[]>? OnFrameCaptured;
        event Action<string>? OnTextRecognized;
        event Action<string>? OnStatusChanged;

        Task StartAsync(int deviceIndex = 0, CancellationToken cancellationToken = default);
        Task StopAsync();
        Task CaptureAndAnalyzeAsync(CancellationToken cancellationToken = default);
        void UpdateSettings(int deviceIndex, int width, int height, float ocrThreshold);
    }
}