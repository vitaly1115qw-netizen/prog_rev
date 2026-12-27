using AssistantApp.Domain.Models;
using System.Collections.ObjectModel;
using System.Threading.Tasks;

namespace AssistantApp.Application.Services;

public interface IFileService
{
    Task<ObservableCollection<FileSystemNode>> LoadProjectTreeAsync(string projectPath);
    //Task<FileViewerContent> OpenFileAsync(string filePath);
    Task<string> ReadFileWithAutoEncodingAsync(string filePath);
    void OpenInDefaultApp(string filePath);
}