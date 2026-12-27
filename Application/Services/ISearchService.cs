// File: AssistantApp.Application/Services/ISearchService.cs
using System.Threading;
using System.Threading.Tasks;

namespace AssistantApp.Application.Services
{
    public interface ISearchService
    {
        Task<string> SearchAsync(string query, CancellationToken cancellationToken = default);
    }
}