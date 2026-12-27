// ============================================================
//  Файл: App.axaml.cs
//  Пространство имён: AssistantApp
//  Описание: Точка входа, DI-регистрация, graceful shutdown.
//
//  РЕВИЗИЯ 23 (DI для самосознания разума):
//  ─────────────────────────────────────────────────────────
//  ЧТО ИЗМЕНИЛОСЬ:
//
//  • Фабрика CognitionLoopService теперь передаёт
//    Cortex и ILlamaService.
//
//    ЗАЧЕМ: без этого DeepReflectAsync и ConsolidateReflectionsAsync
//    НИКОГДА не вызывались. Разум не размышлял о себе —
//    он только реагировал на запросы. Теперь каждые 15 минут
//    (если пользователь не активен) CognitionLoop запускает:
//      1) ConsolidateReflections → self_rule (правила)
//      2) DeepReflect → инсайты + broadcast
//
//    Рев. 3 CognitionLoop уже умеет это — но ему нужны
//    Cortex и ILlamaService (guard на активность пользователя).
//
//  СОХРАНЕНО (рев. 22):
//    • ShutdownRequested → OnShutdownRequested.
//    • LogProcessInventory (диагностика зомби).
//    • Регистрация всех сервисов (кроме одного изменения
//      в фабрике CognitionLoopService).
// ============================================================

using AssistantApp.Application.Services;
using AssistantApp.Domain.Abstractions;
using AssistantApp.Domain.Models;
using AssistantApp.Infrastructure;
using AssistantApp.Infrastructure.Ai;
using AssistantApp.Infrastructure.Ai.Embeddings;
using AssistantApp.Infrastructure.Ai.Neurons;
using AssistantApp.Infrastructure.Ai.Cognition;
using AssistantApp.Infrastructure.Ai.SelfTraining;
using AssistantApp.Infrastructure.Ai.Skills;
using AssistantApp.Infrastructure.CodeGen;
using AssistantApp.Infrastructure.Commands;
using AssistantApp.Infrastructure.Events;
using AssistantApp.Infrastructure.Hardware;
using AssistantApp.Infrastructure.Lifecycle;
using AssistantApp.Infrastructure.Parsing;
using AssistantApp.Infrastructure.Pipeline;
using AssistantApp.Infrastructure.Ai.Reasoning;
using AssistantApp.Infrastructure.Services;
using AssistantApp.Infrastructure.Services.Research;
using AssistantApp.Infrastructure.Services.Web;
using AssistantApp.Infrastructure.Speech;
using AssistantApp.Infrastructure.Vision;
using AssistantApp.Infrastructure.World;
using AssistantApp.Infrastructure.Ai.Differentiable;
using AssistantApp.Infrastructure.Services.Documents;
using AssistantApp.Presentation.Services;
using AssistantApp.Presentation.ViewModels;
using AssistantApp.Presentation.Views;
using AssistantApp.Shared.Configuration;
using AssistantApp.Infrastructure.Learning;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Input.Platform;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AssistantApp.Infrastructure.Time;

namespace AssistantApp;

public class App : global::Avalonia.Application
{
    public IServiceProvider Services { get; private set; } = null!;

    private Task? _heavyInitTask;
    private ServiceCoordinator? _coordinator;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    // ============================================================
    //  ДИАГНОСТИКА: ЛОГИРОВАНИЕ ПРОЦЕССОВ ПРИ СТАРТЕ
    // ============================================================
    private static void LogProcessInventory(LogService log)
    {
        try
        {
            var names = new[] { "gigastt", "python", "python3", "pythonw", "piper" };
            var found = new List<string>();

            foreach (var name in names)
            {
                try
                {
                    var procs = Process.GetProcessesByName(name);
                    if (procs.Length == 0) continue;

                    foreach (var p in procs)
                    {
                        try
                        {
                            string? path = null;
                            try { path = p.MainModule?.FileName; }
                            catch { }
                            found.Add($"  {name} PID={p.Id}, " +
                                      $"path={path ?? "?"}");
                        }
                        catch { }
                        finally { try { p.Dispose(); } catch { } }
                    }
                }
                catch { }
            }

            if (found.Count == 0)
            {
                log.Log(LogLevel.Info,
                    "[App-Diag] Потенциальных зомби при старте не найдено.");
            }
            else
            {
                log.Log(LogLevel.Warning,
                    $"[App-Diag] Найдено {found.Count} процессов при старте:\n" +
                    string.Join("\n", found));
            }
        }
        catch (Exception ex)
        {
            log.Log(LogLevel.Warning, $"[App-Diag] {ex.Message}");
        }
    }

    // ============================================================
    //  ТОЧКА ВХОДА
    // ============================================================
    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is not
            IClassicDesktopStyleApplicationLifetime desktop)
        {
            base.OnFrameworkInitializationCompleted();
            return;
        }

        var log = LogService.Instance;
        var sw = Stopwatch.StartNew();

        log.Log(LogLevel.Info,
            "=============================================");
        log.Log(LogLevel.Info,
            "[App-Init] Запуск AssistantApp (ревизия 23: " +
            "DI для самосознания разума).");
        log.Log(LogLevel.Info,
            "=============================================");

        MainWindowViewModel? mainVm = null;
        MainWindow? mainWindow = null;

        try
        {
            try
            {
                GlobalExceptionHandler.Initialize(log);
                SafeExecutor.SetLogger(log);
                SafeJsonSerializer.SetLogger(log);
            }
            catch (Exception ex)
            {
                log.Log(LogLevel.Warning,
                    $"[App-Init] GlobalExceptionHandler: {ex.Message}");
            }

            try
            {
                var seenExceptions = new HashSet<string>();
                AppDomain.CurrentDomain.FirstChanceException += (s, ev) =>
                {
                    try
                    {
                        var ex = ev.Exception;
                        string key = $"{ex.GetType().FullName}|{ex.StackTrace?.Split('\n').FirstOrDefault()?.Trim()}";
                        if (seenExceptions.Count > 200) seenExceptions.Clear();
                        if (!seenExceptions.Add(key)) return;

                        log.Log(LogLevel.Debug,
                            $"[App-FirstChance] {ex.GetType().Name}: {ex.Message}\n" +
                            $"  Stack: {ex.StackTrace?.Split('\n').FirstOrDefault()?.Trim()}");
                    }
                    catch { }
                };
                log.Log(LogLevel.Info,
                    "[App-Init] FirstChanceException handler установлен.");
            }
            catch (Exception ex)
            {
                log.Log(LogLevel.Warning,
                    $"[App-Init] FirstChanceException: {ex.Message}");
            }

            var config = AppConfigLoader.Load(log);
            Constants.Initialize(config);

            log.Log(LogLevel.Info,
                $"[App-Init] Конфиг загружен. " +
                $"Llama: {Path.GetFileName(Constants.LlamaModelPath)}, " +
                $"AppState: {Constants.AppStateDirectory}.");

#if DEBUG
            LogService.Instance.SetMinLevel(LogLevel.Debug);
#else
            LogService.Instance.SetMinLevel(LogLevel.Info);
#endif

            // ---- Диагностика процессов при старте ----
            LogProcessInventory(log);

            var services = new ServiceCollection();
            RegisterAllServices(services, config, log);
            Services = services.BuildServiceProvider();

            log.Log(LogLevel.Info,
                $"[App-DI] ServiceProvider построен за " +
                $"{sw.ElapsedMilliseconds} мс.");

            mainWindow = Services.GetRequiredService<MainWindow>();
            desktop.MainWindow = mainWindow;

            log.Log(LogLevel.Info,
                $"[App-Init] MainWindow создан за " +
                $"{sw.ElapsedMilliseconds} мс.");

            Exception? vmResolveException = null;

            try
            {
                var vmSw = Stopwatch.StartNew();
                mainVm = Services.GetRequiredService<MainWindowViewModel>();
                vmSw.Stop();

                log.Log(LogLevel.Info,
                    $"[App-VmResolve] Резолв VM за " +
                    $"{vmSw.ElapsedMilliseconds} мс.");

                mainWindow.DataContext = mainVm;

                log.Log(LogLevel.Info,
                    "[App-VmResolve] ✅ DataContext установлен ДО показа окна.");
            }
            catch (Exception ex)
            {
                vmResolveException = ex;
                log.Log(LogLevel.Error,
                    $"[App-VmResolve] ❌ Резолв VM упал: {ex}\n");
            }

            if (mainVm == null)
            {
                log.Log(LogLevel.Error,
                    "[App-VmResolve] Показываю окно ошибки инициализации.");

                try
                {
                    desktop.MainWindow = BuildCrashWindow(
                        vmResolveException
                            ?? new InvalidOperationException(
                                "MainWindowViewModel не разрешился из DI."));
                }
                catch (Exception ex)
                {
                    log.Log(LogLevel.Error,
                        $"[App-VmResolve] Не удалось показать окно ошибки: {ex.Message}");
                    desktop.MainWindow = mainWindow;
                }

                base.OnFrameworkInitializationCompleted();
                return;
            }

            try
            {
                SetupShutdownHandler(mainVm, log);
                log.Log(LogLevel.Info,
                    "[App-VmResolve] ✅ Shutdown handler готов.");
            }
            catch (Exception ex)
            {
                log.Log(LogLevel.Warning,
                    $"[App-VmResolve] Shutdown handler: {ex.Message}");
            }

            base.OnFrameworkInitializationCompleted();

            log.Log(LogLevel.Info,
                $"[App-Init] ✅ UI показан за " +
                $"{sw.ElapsedMilliseconds} мс. Тяжёлая инициализация — в фоне.");

            var vmForInit = mainVm;
            _ = Task.Run(async () =>
            {
                var initSw = Stopwatch.StartNew();
                try
                {
                    await vmForInit.InitializeAfterLoadAsync()
                        .ConfigureAwait(false);
                    initSw.Stop();
                    log.Log(LogLevel.Info,
                        $"[App-VmResolve] ✅ InitializeAfterLoadAsync " +
                        $"завершён за {initSw.ElapsedMilliseconds} мс.");
                }
                catch (Exception ex)
                {
                    initSw.Stop();
                    log.Log(LogLevel.Error,
                        $"[App-VmResolve] ❌ InitializeAfterLoadAsync " +
                        $"упал через {initSw.ElapsedMilliseconds} мс: {ex}");
                }
            });

            _heavyInitTask = Task.Run(() =>
            {
                SubscribeToResourcePolicy(log);

                try
                {
                    InitializeHeavyServicesAsync(Services, log)
                        .GetAwaiter().GetResult();
                }
                catch (Exception ex)
                {
                    log.Log(LogLevel.Error,
                        $"[App-HeavyInit] {ex.Message}");
                }
            });
        }
        catch (Exception ex)
        {
            HandleStartupError(ex, desktop, log);
            try { base.OnFrameworkInitializationCompleted(); } catch { }
            return;
        }
    }

    // ============================================================
    //  ТЯЖЁЛАЯ ИНИЦИАЛИЗАЦИЯ
    // ============================================================
    private async Task InitializeHeavyServicesAsync(
        IServiceProvider services,
        LogService log)
    {
        var sw = Stopwatch.StartNew();

        log.Log(LogLevel.Info,
            "[App-HeavyInit] ═══ Начало фоновой инициализации ═══");

        try
        {
            var nn = services.GetRequiredService<NeuronNetwork>();
            var nnSw = Stopwatch.StartNew();

            log.Log(LogLevel.Info,
                "[App-HeavyInit] 1/6 Инициализация NeuronNetwork...");

            await nn.InitializeAsync().ConfigureAwait(false);

            nnSw.Stop();
            log.Log(LogLevel.Info,
                $"[App-HeavyInit] ✅ NeuronNetwork готов за " +
                $"{nnSw.ElapsedMilliseconds} мс: " +
                $"{nn.CommandNeuronCount} команд, " +
                $"{nn.MemoryNeuronCount} памяти, " +
                $"{nn.SynapseCount} связей.");
        }
        catch (Exception ex)
        {
            log.Log(LogLevel.Error,
                $"[App-HeavyInit] ❌ NeuronNetwork.Initialize: {ex}");
        }

        try
        {
            log.Log(LogLevel.Info,
                "[App-HeavyInit] 2/6 AttachLexicon к Mind...");

            var sharedLexicon =
                services.GetRequiredService<LexiconService>();
            var mind = services.GetRequiredService<Mind>();
            mind.AttachLexicon(sharedLexicon);

            log.Log(LogLevel.Info,
                "[App-HeavyInit] ✅ LexiconService присоединён к Mind.");
        }
        catch (Exception ex)
        {
            log.Log(LogLevel.Error,
                $"[App-HeavyInit] ❌ AttachLexicon: {ex}");
        }

        try
        {
            log.Log(LogLevel.Info,
                "[App-HeavyInit] 2.5/6 AttachBrain к Mind...");

            var bridge = services.GetService<BrainMindBridge>();
            var mind = services.GetRequiredService<Mind>();

            if (bridge != null)
            {
                mind.AttachBrain(bridge);
                log.Log(LogLevel.Info,
                    "[App-HeavyInit] ✅ BrainMindBridge присоединён " +
                    $"к Mind. ActionMap={bridge.Brain.ActionMap.Count}, " +
                    $"клеток={bridge.Brain.Network.Cells.Count}.");
            }
            else
            {
                log.Log(LogLevel.Warning,
                    "[App-HeavyInit] ⚠ BrainMindBridge не разрешён из DI.");
            }
        }
        catch (Exception ex)
        {
            log.Log(LogLevel.Error,
                $"[App-HeavyInit] ❌ AttachBrain: {ex}");
        }

        try
        {
            log.Log(LogLevel.Info,
                "[App-HeavyInit] 3/6 Регистрация команд...");

            var commandRegistry =
                services.GetRequiredService<CommandRegistry>();
            var commands = services.GetServices<ICommand>();

            int count = 0;
            foreach (var cmd in commands)
            {
                try
                {
                    commandRegistry.Register(cmd);
                    count++;
                }
                catch (Exception ex)
                {
                    log.Log(LogLevel.Error,
                        $"[App-HeavyInit] Ошибка регистрации команды " +
                        $"'{cmd?.GetType().Name ?? "null"}': {ex.Message}");
                }
            }

            log.Log(LogLevel.Info,
                $"[App-HeavyInit] ✅ Зарегистрировано {count} команд.");
        }
        catch (Exception ex)
        {
            log.Log(LogLevel.Error,
                $"[App-HeavyInit] ❌ Регистрация команд: {ex}");
        }

        try
        {
            log.Log(LogLevel.Info,
                "[App-HeavyInit] 4/6 Старт сервисов через координатор...");

            var coordinator = new ServiceCoordinator(log);

            RegisterManagedService<IAiService>(
                services, coordinator, "AiService",
                ServiceStartupPriority.Critical);
            RegisterManagedService<IEventBus>(
                services, coordinator, "EventBus",
                ServiceStartupPriority.Critical);
            RegisterManagedService<Mind>(
                services, coordinator, "Mind",
                ServiceStartupPriority.Normal);
            RegisterManagedService<SensorHub>(
                services, coordinator, "SensorHub",
                ServiceStartupPriority.Normal);
            RegisterManagedService<IVoiceService>(
                services, coordinator, "VoiceService",
                ServiceStartupPriority.Normal);
            RegisterManagedService<ICameraService>(
                services, coordinator, "CameraService",
                ServiceStartupPriority.Normal);
            RegisterManagedService<CognitionLoopService>(
                services, coordinator, "CognitionLoopService",
                ServiceStartupPriority.Background);

            // П-26: фоновый эволюционный цикл — запускается
            // после критических сервисов (Background).
            RegisterManagedService<EvolutionRunner>(
                services, coordinator, "EvolutionRunner",
                ServiceStartupPriority.Background);

            // П-57: канал обучения от учителя — Background.
            RegisterManagedService<TrainingChannelService>(
                services, coordinator, "TrainingChannelService",
                ServiceStartupPriority.Background);

            // П-64: внутренний монолог — Background (лёгкий контур).
            RegisterManagedService<InnerMonologueService>(
                services, coordinator, "InnerMonologueService",
                ServiceStartupPriority.Background);

            // П-64 ПОРЦИЯ 2+4: экспериментатор — Background.
            RegisterManagedService<ExperimentRunner>(
                services, coordinator, "ExperimentRunner",
                ServiceStartupPriority.Background);

            _coordinator = coordinator;

            log.Log(LogLevel.Info,
                $"[App-HeavyInit] Зарегистрировано " +
                $"{coordinator.GetRegisteredCount()} сервисов.");

            await coordinator.StartAllAsync().ConfigureAwait(false);

            log.Log(LogLevel.Info,
                "[App-HeavyInit] ✅ Все сервисы запущены.");
        }
        catch (Exception ex)
        {
            log.Log(LogLevel.Error,
                $"[App-HeavyInit] ❌ Старт сервисов: {ex}. " +
                $"Приложение работает в ограниченном режиме.");
        }

        try
        {
            log.Log(LogLevel.Info,
                "[App-HeavyInit] 5/6 Загрузка промптов...");

            var promptManager = services.GetRequiredService<PromptManager>();
            await promptManager.Reload().ConfigureAwait(false);

            log.Log(LogLevel.Info,
                "[App-HeavyInit] ✅ Промпты загружены.");
        }
        catch (Exception ex)
        {
            log.Log(LogLevel.Warning,
                $"[App-HeavyInit] Промпты: {ex.Message}");
        }

        sw.Stop();
        log.Log(LogLevel.Info,
            $"[App-HeavyInit] ═══ Завершено за " +
            $"{sw.ElapsedMilliseconds} мс ═══");
    }

    // ============================================================
    //  DI-РЕГИСТРАЦИЯ
    // ============================================================
    private void RegisterAllServices(
        IServiceCollection services,
        AppConfig config,
        LogService log)
    {
        services.AddSingleton(config);
        services.AddSingleton<LogService>(p => LogService.Instance);

        services.AddSingleton<PromptManager>(p =>
            new PromptManager(p.GetRequiredService<LogService>()));

        services.AddSingleton<IntelligentLlamaParser>();
        services.AddSingleton<UserModelService>();

        services.AddSingleton<IEmbeddingService>(p =>
        {
            var lg = p.GetRequiredService<LogService>();
            var cfg = p.GetRequiredService<AppConfig>();
            string vecPath = cfg.ModelPaths.FastText;

            if (string.IsNullOrEmpty(vecPath) || !File.Exists(vecPath))
            {
                lg.Log(LogLevel.Error,
                    $"[App-DI] Файл эмбеддингов не найден: {vecPath}.");
                return new NullEmbeddingService();
            }

            return new FastTextEmbeddingService(lg, vecPath);
        });

        services.AddSingleton<TextVectorizer>(p =>
            new TextVectorizer(
                p.GetRequiredService<IEmbeddingService>(),
                p.GetRequiredService<LogService>()));

        services.AddSingleton<HardwareProfile>(p =>
        {
            var lg = p.GetRequiredService<LogService>();
            var profile = HardwareProfile.CreateDefault();
            var profiler = new HardwareProfiler(lg);
            _ = profiler.PopulateAsync(profile);
            return profile;
        });

        services.AddSingleton<IMemory, Memory>();

        services.AddSingleton<NeuronNetwork>(p =>
            new NeuronNetwork(
                p.GetRequiredService<LogService>(),
                p.GetRequiredService<TextVectorizer>()));

        services.AddSingleton<BrainMindBridge>(p =>
        {
            var lg = p.GetRequiredService<LogService>();
            var legacy = p.GetRequiredService<NeuronNetwork>();
            var bridge = new BrainMindBridge(lg, legacy);
            bridge.Start();
            return bridge;
        });

        services.AddSingleton<ActionVocabulary>(p =>
            new ActionVocabulary(p.GetRequiredService<LogService>()));

        services.AddSingleton<WorldModelPredictor>(p =>
            new WorldModelPredictor(
                p.GetRequiredService<LogService>(),
                stateDim: 300,
                actionEmbedDim: 32,
                hidden1Size: 128,
                hidden2Size: 64,
                maxActions: ActionVocabulary.MaxActions,
                learningRate: 0.001f));

        services.AddSingleton<WorldModelTrainer>(p =>
            new WorldModelTrainer(
                p.GetRequiredService<LogService>(),
                p.GetRequiredService<MindEpisodeStore>(),
                p.GetRequiredService<WorldModelPredictor>(),
                p.GetRequiredService<ActionVocabulary>()));

        services.AddSingleton<CuriosityTracker>(p =>
            new CuriosityTracker(
                p.GetRequiredService<LogService>(),
                p.GetRequiredService<MindEpisodeStore>(),
                p.GetRequiredService<WorldModelPredictor>(),
                p.GetRequiredService<ActionVocabulary>(),
                p.GetService<GlobalWorkspace>()));

        services.AddSingleton<ModelBasedPlanner>(p =>
            new ModelBasedPlanner(
                p.GetRequiredService<LogService>(),
                p.GetRequiredService<WorldModelPredictor>(),
                p.GetRequiredService<ActionVocabulary>(),
                p.GetService<CuriosityTracker>()));

        services.AddSingleton<RolloutPlanner>(p =>
            new RolloutPlanner(
                p.GetRequiredService<LogService>(),
                p.GetRequiredService<WorldModelPredictor>(),
                p.GetRequiredService<ActionVocabulary>(),
                p.GetService<ValueFunction>()));

        services.AddSingleton<ValueFunction>(p =>
            new ValueFunction(
                p.GetRequiredService<LogService>(),
                stateDim: 300,
                hidden1Size: 128,
                hidden2Size: 64,
                learningRate: 0.001f));

        services.AddSingleton<ValueFunctionTrainer>(p =>
            new ValueFunctionTrainer(
                p.GetRequiredService<LogService>(),
                p.GetRequiredService<MindEpisodeStore>(),
                p.GetRequiredService<ValueFunction>()));

        services.AddSingleton<OfflineDreamer>(p =>
            new OfflineDreamer(
                p.GetRequiredService<LogService>(),
                p.GetRequiredService<MindEpisodeStore>(),
                p.GetRequiredService<WorldModelPredictor>(),
                p.GetRequiredService<ActionVocabulary>()));

        // ═══════════════════════════════════════════════════════════
        //  РЕВИЗИЯ 23: CognitionLoopService получает Cortex
        //  и ILlamaService.
        //  ─────────────────────────────────────────────────────────
        //  Без этого DeepReflectAsync и ConsolidateReflectionsAsync
        //  НИКОГДА не вызывались — разум не размышлял о себе.
        //
        //  Теперь каждые 15 минут (если пользователь не активен)
        //  фоновая петля запускает:
        //    1) ConsolidateReflections → self_rule (правила)
        //    2) DeepReflect → инсайты + broadcast
        // ═══════════════════════════════════════════════════════════
        services.AddSingleton<CognitionLoopService>(p =>
            new CognitionLoopService(
                p.GetRequiredService<LogService>(),
                p.GetRequiredService<WorldModelTrainer>(),
                p.GetRequiredService<CuriosityTracker>(),
                p.GetRequiredService<OfflineDreamer>(),
                p.GetRequiredService<ValueFunctionTrainer>(),
                p.GetService<ResourceMonitor>(),
                p.GetService<Cortex>(),
                p.GetService<ILlamaService>()));

        services.AddSingleton<MaturityTracker>(p =>
            new MaturityTracker(p.GetRequiredService<LogService>()));

        services.AddSingleton<InstalledProgramsService>(p =>
            new InstalledProgramsService(
                p.GetRequiredService<LogService>()));

        services.AddSingleton<MindEpisodeStore>(p =>
            new MindEpisodeStore(
                p.GetRequiredService<LogService>(),
                p.GetRequiredService<NeuronNetwork>(),
                p.GetRequiredService<TextVectorizer>()));

        services.AddSingleton<WindowInventory>(p =>
            new WindowInventory(p.GetRequiredService<LogService>()));

        services.AddSingleton<LexiconService>(p =>
            new LexiconService(
                p.GetRequiredService<LogService>(),
                p.GetRequiredService<IMemory>()));

        string llamaModelPath = config.ModelPaths.Llama;
        if (string.IsNullOrEmpty(llamaModelPath) ||
            !File.Exists(llamaModelPath))
        {
            string fallback = Path.Combine(
                AppContext.BaseDirectory, "Data",
                "qwen2.5-coder-7b-instruct-q4_k_m.gguf");

            log.Log(LogLevel.Warning,
                $"[App-DI] Модель не найдена: {llamaModelPath}. " +
                $"Fallback: {fallback}.");

            llamaModelPath = fallback;
        }

        services.AddSingleton<ILlamaService>(p =>
            new LlamaNlgService(
                llamaModelPath,
                p.GetRequiredService<PromptManager>(),
                p.GetRequiredService<IntelligentLlamaParser>(),
                p.GetRequiredService<AppConfig>(),
                p.GetRequiredService<LogService>(),
                p.GetService<ResourceMonitor>(),
                p.GetService<HardwareProfile>()));

        services.AddSingleton<ProjectManager>();
        services.AddSingleton<IFileService, FileService>();
        services.AddSingleton<IEntityManager, EntityManager>();

        services.AddSingleton<ResourceMonitor>(p =>
            new ResourceMonitor(
                p.GetRequiredService<LogService>(),
                p.GetRequiredService<AppConfig>()));

        services.AddSingleton<IEventBus, EventBus>();
        services.AddSingleton<SelfModel>(p => new SelfModel());
        services.AddSingleton<EmotionState>(p => new EmotionState());
        services.AddSingleton<SelfEsteemService>();
        services.AddSingleton<MetacognitionService>();
        services.AddSingleton<IWorldModel>(p =>
            new WorldModel(
                p.GetRequiredService<LogService>(),
                p.GetRequiredService<IEventBus>(),
                p.GetRequiredService<TextVectorizer>(),
                p.GetService<LexiconService>()));
        services.AddSingleton<GlobalWorkspace>(p =>
            new GlobalWorkspace(p.GetRequiredService<LogService>()));

        services.AddSingleton<WebSearchService>(p =>
            new WebSearchService(
                p.GetRequiredService<LogService>(),
                p.GetService<ResourceMonitor>()));

        services.AddSingleton<ISearchService>(p =>
            p.GetRequiredService<WebSearchService>());

        services.AddSingleton<InternetLearningService>(p =>
            new InternetLearningService(
                p.GetRequiredService<WebSearchService>(),
                p.GetRequiredService<InternetResearchService>(),
                p.GetRequiredService<IMemory>(),
                p.GetRequiredService<LogService>(),
                p.GetRequiredService<ILlamaService>()));

        services.AddSingleton<WebContentFetcher>(p =>
            new WebContentFetcher(
                p.GetRequiredService<LogService>()));

        services.AddSingleton<HtmlContentExtractor>(p =>
            new HtmlContentExtractor(
                p.GetRequiredService<LogService>()));

        services.AddSingleton<IPdfTextExtractor>(p =>
            new PdfTextExtractor(
                p.GetRequiredService<LogService>()));

        services.AddSingleton<InternetResearchService>(p =>
            new InternetResearchService(
                p.GetRequiredService<LogService>(),
                p.GetRequiredService<WebSearchService>(),
                p.GetRequiredService<WebContentFetcher>(),
                p.GetRequiredService<HtmlContentExtractor>(),
                p.GetRequiredService<ILlamaService>(),
                p.GetService<ResourceMonitor>(),
                p.GetRequiredService<IPdfTextExtractor>()));

        string botToken = GetBotTokenFromConfig();

        if (!string.IsNullOrEmpty(botToken))
        {
            services.AddSingleton<IMessengerService>(p =>
                new MaxMessengerService(
                    botToken,
                    p.GetRequiredService<LogService>(),
                    "https://platform-api2.max.ru"));
        }
        else
        {
            services.AddSingleton<IMessengerService,
                MockMessengerService>();
        }

        services.AddSingleton<IFilePickerService>(p =>
            new AvaloniaFilePickerService(
                p.GetRequiredService<LogService>()));

        services.AddSingleton<CommandRegistry>(p =>
            new CommandRegistry(p.GetRequiredService<LogService>()));

        // П-27 ч.2: инициализация знаний API программ.
        AssistantApp.Infrastructure.Services.ApiKnowledgeService
            .Initialize(Path.Combine(
                AppDomain.CurrentDomain.BaseDirectory, "Data"));

        services.AddSingleton<ICommand, RunProgramCommand>();
        services.AddSingleton<ICommand, SendKeysCommand>();
        services.AddSingleton<ICommand>(p =>
            new WindowControlCommand(
                p.GetService<LexiconService>()));
        services.AddSingleton<ICommand, MouseControlCommand>();
        services.AddSingleton<ICommand, ReadTextFromWindowCommand>();
        services.AddSingleton<ICommand, CaptureVisionCommand>();
        services.AddSingleton<ICommand, ListWindowsCommand>();
        services.AddSingleton<ICommand, GetUserContextCommand>();
        services.AddSingleton<ICommand, GetWorldStateCommand>();

        services.AddSingleton<ICommand>(p =>
            new SearchWebCommand(
                p.GetRequiredService<InternetResearchService>(),
                p.GetRequiredService<WebSearchService>(),
                p.GetRequiredService<LogService>()));
        services.AddSingleton<ICommand, OpenUrlCommand>();
        services.AddSingleton<ICommand, ApiCallCommand>();
        services.AddSingleton<ICommand, ParseWebCommand>();
        services.AddSingleton<ICommand, GetClipboardCommand>();
        services.AddSingleton<ICommand, SetClipboardCommand>();
        services.AddSingleton<ICommand, ReadFileCommand>();
        services.AddSingleton<ICommand, WriteFileCommand>();
        services.AddSingleton<ICommand, CreateFolderCommand>();
        services.AddSingleton<ICommand, CreateFileCommand>();
        services.AddSingleton<ICommand, AppendFileCommand>();
        services.AddSingleton<ICommand, CopyFileCommand>();
        services.AddSingleton<ICommand, MoveFileCommand>();
        services.AddSingleton<ICommand, DeleteFileCommand>();
        services.AddSingleton<ICommand, RenameFileCommand>();
        services.AddSingleton<ICommand, ListDirectoryCommand>();
        services.AddSingleton<ICommand, GetFileInfoCommand>();
        services.AddSingleton<ICommand, FindFilesCommand>();
        services.AddSingleton<ICommand, OpenFileCommand>();
        services.AddSingleton<ICommand, GetDrivesCommand>();
        services.AddSingleton<ICommand, GetInstalledProgramsCommand>();
        services.AddSingleton<ICommand, EnvCommand>();

        services.AddSingleton<ICommand, CreateEntityCommand>();
        services.AddSingleton<ICommand, LearnProgramAPICommand>();

        services.AddSingleton<ExecutorService>(p =>
            new ExecutorService(
                p.GetRequiredService<CommandRegistry>(),
                p.GetRequiredService<LogService>()));

        services.AddSingleton<ICommand>(p =>
            new ExcelControlCommand(
                p.GetRequiredService<LogService>(),
                p.GetService<IWorkSessionManager>()));

        // П-27: универсальный COM-мост — самопознание API
        // приложений (Excel, Word, AutoCAD, ...) с ростом знаний.
        services.AddSingleton<ICommand>(p =>
            new ComApiCommand(
                p.GetRequiredService<LogService>(),
                p.GetService<IMemory>()));

        // П-28: недостающие примитивы ФС — чтение, поиск
        // по содержимому, zip, хеш, сводка каталога.
        services.AddSingleton<ICommand>(p =>
            new FileSystemExtraCommand(
                p.GetRequiredService<LogService>()));
        services.AddSingleton<ICommand>(p =>
            new WordControlCommand(
                p.GetRequiredService<LogService>(),
                p.GetService<IWorkSessionManager>()));
        services.AddSingleton<ICommand>(p =>
            new BrowserControlCommand(
                p.GetRequiredService<LogService>(),
                p.GetService<IWorkSessionManager>()));
        services.AddSingleton<ICommand>(p =>
            new AutoCADControlCommand(
                p.GetRequiredService<LogService>(),
                p.GetService<IWorkSessionManager>()));

        services.AddSingleton<ICommand>(p =>
            new DocumentAnalysisCommand(
                p.GetRequiredService<ILlamaService>(),
                p.GetRequiredService<IMemory>(),
                p.GetRequiredService<TextVectorizer>(),
                p.GetRequiredService<LogService>(),
                p.GetService<IVisionService>(),
                p.GetRequiredService<IFilePickerService>(),
                p.GetService<LexiconService>()));

        services.AddSingleton<IAiService>(p =>
            new AiService(
                p.GetRequiredService<ILlamaService>(),
                p.GetRequiredService<LogService>(),
                p.GetRequiredService<IMemory>(),
                p.GetRequiredService<PromptManager>(),
                p.GetRequiredService<IntelligentLlamaParser>(),
                p.GetRequiredService<NeuronNetwork>(),
                p.GetRequiredService<MaturityTracker>(),
                p.GetRequiredService<MindEpisodeStore>(),
                p.GetRequiredService<TextVectorizer>(),
                p.GetService<ResourceMonitor>()));

        services.AddSingleton<PlannerService>();
        services.AddSingleton<IPlanner>(p =>
            p.GetRequiredService<PlannerService>());

        services.AddSingleton<WorkSessionManager>(p =>
            new WorkSessionManager(p.GetRequiredService<LogService>()));
        services.AddSingleton<IWorkSessionManager>(p =>
            p.GetRequiredService<WorkSessionManager>());

        services.AddSingleton<CodeGenerator>(p =>
            new CodeGenerator(
                p.GetRequiredService<ILlamaService>(),
                p.GetRequiredService<LogService>(),
                p.GetRequiredService<PromptManager>()));

        services.AddSingleton<SelfEvolutionService>(p =>
            new SelfEvolutionService(
                p.GetRequiredService<LogService>(),
                p.GetRequiredService<ILlamaService>(),
                p.GetRequiredService<CodeGenerator>(),
                p.GetRequiredService<CommandRegistry>(),
                p.GetRequiredService<IMemory>(),
                p.GetRequiredService<PromptManager>(),
                p.GetService<NeuronNetwork>(),
                p.GetService<MindEpisodeStore>(),
                p.GetService<LexiconService>()));

        // П-26: система самодоработки кода.
        services.AddSingleton<EvolutionRunner>(p =>
            new EvolutionRunner(
                p.GetRequiredService<ILlamaService>(),
                p.GetRequiredService<LogService>(),
                // П-48: автономное познание — свои цели и наблюдения.
                p.GetService<GoalManager>(),
                p.GetRequiredService<IMemory>(),
                // РЕВИЗИЯ E: инициатива наружу.
                p.GetService<InitiativeChannelService>()));

        // РЕВИЗИЯ E: канал инициативы — разум сам сообщает
        // о сделанных открытиях и закрытых вопросах.
        services.AddSingleton<ReasoningTuner>(p =>
            new ReasoningTuner(
                p.GetRequiredService<LogService>()));

        services.AddSingleton<InitiativeChannelService>(p =>
            new InitiativeChannelService(
                p.GetRequiredService<LogService>()));

        // П-62 «Контур боли»: управление самоправкой кода.
        services.AddSingleton<ICommand>(p =>
            new SelfRepairControlCommand(
                p.GetRequiredService<EvolutionRunner>()));

        // П-57: файловый канал обучения — учитель (Алиса) пишет
        // задания в Training/inbox, разум отвечает в Training/outbox.
        services.AddSingleton<TrainingChannelService>(p =>
            new TrainingChannelService(
                p.GetRequiredService<Mind>(),
                p.GetRequiredService<IMemory>(),
                p.GetRequiredService<LogService>()));

        // П-64 «Внутренняя жизнь»: монолог — разум думает о себе
        // между запросами. Порция 1 ревизии. ПОРЦИЯ 3: добавлен Cortex —
        // пробуждён мёртвый контур Cortex.InnerDialogueAsync.
        services.AddSingleton<InnerMonologueService>(p =>
            new InnerMonologueService(
                p.GetRequiredService<ILlamaService>(),
                p.GetRequiredService<IMemory>(),
                p.GetRequiredService<MindEpisodeStore>(),
                p.GetRequiredService<NarrativeSelfService>(),
                p.GetService<Cortex>(),
                p.GetRequiredService<LogService>()));

        // П-64 ПОРЦИЯ 2+4: экспериментатор — гипотеза → безопасный
        // реальный эксперимент → сравнение с предсказанием → правило
        // в память; плюс дневник роста раз в сутки.
        services.AddSingleton<ExperimentRunner>(p =>
            new ExperimentRunner(
                p.GetRequiredService<ILlamaService>(),
                p.GetRequiredService<IMemory>(),
                p.GetRequiredService<CommandRegistry>(),
                p.GetRequiredService<LogService>(),
                p.GetService<NarrativeSelfService>(),
                p.GetService<MindEpisodeStore>()));

        // П-30: самотесты — универсальные проверки возможностей.
        services.AddSingleton<AssistantApp.Infrastructure.Services.SelfTestService>(p =>
            new AssistantApp.Infrastructure.Services.SelfTestService(
                p.GetRequiredService<CommandRegistry>(),
                p.GetRequiredService<LogService>(),
                p.GetRequiredService<IMemory>(),
                p.GetRequiredService<ILlamaService>(),
                p.GetService<SkillLibrary>(),
                p.GetService<EvolutionRunner>(),
                // П-44: тренировочный контур — эпизоды, нейросеть, векторизация.
                p.GetService<MindEpisodeStore>(),
                p.GetService<NeuronNetwork>(),
                p.GetRequiredService<TextVectorizer>()));

        services.AddSingleton<GoalManager>(p =>
            new GoalManager(
                p.GetRequiredService<ILlamaService>(),
                p.GetRequiredService<IMemory>(),
                p.GetRequiredService<InternetLearningService>(),
                p.GetRequiredService<IAiService>(),
                p.GetRequiredService<LogService>(),
                p.GetService<ResourceMonitor>(),
                p.GetRequiredService<PromptManager>(),
                p.GetRequiredService<IntelligentLlamaParser>(),
                p.GetRequiredService<SelfModel>(),
                p.GetService<EmotionState>(),
                p.GetService<NeuronNetwork>(),
                p.GetService<MaturityTracker>(),
                p.GetService<MindEpisodeStore>(),
                p.GetService<CuriosityTracker>(),
                p.GetService<MetaParameterStore>(),
                // РЕВИЗИЯ E: инсайты обучения в канал инициативы.
                p.GetService<InitiativeChannelService>()));

        services.AddSingleton<MetaParameterStore>(p =>
            new MetaParameterStore(
                p.GetRequiredService<ILlamaService>(),
                p.GetRequiredService<IntelligentLlamaParser>(),
                p.GetRequiredService<LogService>()));

        services.AddSingleton<LongTermMemoryAnalyzer>(p =>
            new LongTermMemoryAnalyzer(
                p.GetRequiredService<IMemory>(),
                p.GetRequiredService<NeuronNetwork>(),
                p.GetRequiredService<MindEpisodeStore>(),
                p.GetRequiredService<LogService>(),
                p.GetRequiredService<LexiconService>()));

        services.AddSingleton<SkillLibrary>(p =>
            new SkillLibrary(
                p.GetRequiredService<LogService>(),
                p.GetRequiredService<TextVectorizer>(),
                p.GetRequiredService<NeuronNetwork>()));

        services.AddSingleton<NarrativeSelfService>(p =>
            new NarrativeSelfService(
                p.GetRequiredService<LogService>(),
                p.GetRequiredService<SelfModel>(),
                p.GetRequiredService<IMemory>()));

        services.AddSingleton<IntentClassifier>(p =>
            new IntentClassifier(
                p.GetRequiredService<ILlamaService>(),
                p.GetRequiredService<LogService>(),
                p.GetRequiredService<IntelligentLlamaParser>(),
                p.GetRequiredService<PromptManager>(),
                p.GetRequiredService<LexiconService>()));

        services.AddSingleton<AttentionManager>(p =>
            new AttentionManager(
                p.GetRequiredService<LogService>(),
                p.GetRequiredService<GlobalWorkspace>()));

        services.AddSingleton<ValuesChecker>(p =>
            new ValuesChecker(p.GetRequiredService<LogService>()));

        services.AddSingleton<MindStateStore>(p =>
            new MindStateStore(p.GetRequiredService<LogService>()));

        services.AddSingleton<SelfModelEvolver>(p =>
            new SelfModelEvolver(
                p.GetRequiredService<LogService>(),
                p.GetRequiredService<SelfModel>()));

        services.AddSingleton<GoalLifecycleService>(p =>
            new GoalLifecycleService(
                p.GetRequiredService<LogService>()));

        services.AddSingleton<SemanticMemoryRag>(p =>
            new SemanticMemoryRag(
                p.GetRequiredService<IMemory>(),
                p.GetRequiredService<TextVectorizer>(),
                p.GetRequiredService<LogService>()));

        services.AddSingleton<SkillGapAnalyzer>(p =>
            new SkillGapAnalyzer(
                p.GetRequiredService<LogService>(),
                p.GetRequiredService<NeuronNetwork>()));

        services.AddSingleton<CurriculumPlanner>(p =>
            new CurriculumPlanner(
                p.GetRequiredService<SkillGapAnalyzer>(),
                p.GetRequiredService<ILlamaService>(),
                p.GetRequiredService<CommandRegistry>(),
                p.GetRequiredService<NeuronNetwork>(),
                p.GetRequiredService<LogService>(),
                p.GetRequiredService<LexiconService>()));

        services.AddSingleton<SelfTrainingService>(p =>
            new SelfTrainingService(
                p.GetRequiredService<ILlamaService>(),
                p.GetRequiredService<NeuronNetwork>(),
                p.GetRequiredService<MindEpisodeStore>(),
                p.GetRequiredService<TextVectorizer>(),
                p.GetRequiredService<CommandRegistry>(),
                p.GetRequiredService<LogService>(),
                p.GetService<SkillGapAnalyzer>(),
                p.GetService<CurriculumPlanner>(),
                p.GetService<CuriosityTracker>(),
                p.GetRequiredService<LexiconService>()));

        services.AddSingleton<ICommand>(p =>
            new SelfTrainingControlCommand(
                p.GetRequiredService<SelfTrainingService>()));

        services.AddSingleton<Cortex>(p =>
            new Cortex(
                p.GetRequiredService<ILlamaService>(),
                p.GetRequiredService<IMemory>(),
                p.GetRequiredService<PromptManager>(),
                p.GetRequiredService<IntelligentLlamaParser>(),
                p.GetRequiredService<LogService>(),
                p.GetRequiredService<SelfModel>(),
                p.GetRequiredService<EmotionState>(),
                p.GetRequiredService<GlobalWorkspace>(),
                p.GetService<NeuronNetwork>(),
                p.GetService<MaturityTracker>(),
                p.GetService<MindEpisodeStore>(),
                p.GetService<NarrativeSelfService>(),
                p.GetService<WorldModelPredictor>(),
                p.GetService<CuriosityTracker>(),
                p.GetService<ActionVocabulary>(),
                p.GetService<SkillLibrary>(),
                p.GetService<MetaParameterStore>()));

        services.AddSingleton<Mind>(p =>
            new Mind(
                p.GetRequiredService<ILlamaService>(),
                p.GetRequiredService<IMemory>(),
                p.GetRequiredService<PromptManager>(),
                p.GetRequiredService<IntelligentLlamaParser>(),
                p.GetRequiredService<LogService>(),
                p.GetRequiredService<SelfModel>(),
                p.GetRequiredService<EmotionState>(),
                p.GetRequiredService<IWorldModel>(),
                p.GetRequiredService<IWorkSessionManager>(),
                p.GetRequiredService<GlobalWorkspace>(),
                p.GetRequiredService<ExecutorService>(),
                p.GetRequiredService<UserModelService>(),
                p.GetRequiredService<TextVectorizer>(),
                p.GetRequiredService<MindEpisodeStore>(),
                p.GetRequiredService<WindowInventory>(),
                p.GetRequiredService<NeuronNetwork>(),
                p.GetRequiredService<MaturityTracker>(),
                p.GetRequiredService<InstalledProgramsService>(),
                p.GetService<CommandRegistry>(),
                p.GetService<SkillLibrary>(),
                p.GetService<NarrativeSelfService>(),
                p.GetService<IntentClassifier>(),
                p.GetService<AttentionManager>(),
                p.GetService<ValuesChecker>(),
                p.GetService<MindStateStore>(),
                p.GetService<SelfModelEvolver>(),
                p.GetService<GoalLifecycleService>(),
                p.GetService<SemanticMemoryRag>(),
                p.GetService<SelfTrainingService>(),
                p.GetService<Cortex>(),
                p.GetService<MetaParameterStore>(),
                p.GetService<LongTermMemoryAnalyzer>(),
                p.GetService<ResourceMonitor>(),
                p.GetService<SelfEvolutionService>(),
                p.GetService<WorldModelTrainer>(),
                p.GetService<CuriosityTracker>(),
                p.GetService<ModelBasedPlanner>(),
                p.GetService<RolloutPlanner>(),
                // РЕВИЗИЯ 23 (закрытая DI-дыра) + РЕВИЗИЯ E:
                p.GetService<ReasoningTuner>(),
                p.GetService<InitiativeChannelService>()));

        services.AddSingleton<SensorHub>();

        services.AddSingleton<CallDetector>(p =>
            new CallDetector(
                p.GetRequiredService<LogService>(),
                p.GetService<UserModelService>(),
                p.GetService<LexiconService>()));

        string gigasttPath = Path.Combine(
            AppContext.BaseDirectory, "Tools", "gigastt.exe");

        if (File.Exists(gigasttPath))
        {
            services.AddSingleton<ISpeechRecognitionService>(p =>
                new GigaAMRecognitionService(
                    p.GetRequiredService<LogService>(),
                    p.GetRequiredService<IEventBus>(),
                    gigasttPath,
                    port: 9876));
        }
        else
        {
            services.AddSingleton<ISpeechRecognitionService,
                MockSpeechRecognitionService>();
        }

        string piperPath = Path.Combine(
            AppContext.BaseDirectory, "Data", "piper", "piper.exe");
        string piperModelPath = Path.Combine(
            AppContext.BaseDirectory, "Data", "piper",
            "ru_RU-dmitri-medium.onnx");

        if (File.Exists(piperPath) && File.Exists(piperModelPath))
        {
            services.AddSingleton<ISpeechSynthesisService>(p =>
                new PiperTtsService(
                    p.GetRequiredService<LogService>(),
                    piperPath,
                    piperModelPath));
        }
        else
        {
            services.AddSingleton<ISpeechSynthesisService,
                MockSpeechSynthesisService>();
        }

        services.AddSingleton<VoicePipeline>();
        services.AddSingleton<TtsPipeline>();

        services.AddSingleton<DictationSession>(p =>
            new DictationSession(p.GetRequiredService<LogService>()));

        services.AddSingleton<TextFormatterService>(p =>
            new TextFormatterService(
                p.GetRequiredService<ILlamaService>(),
                p.GetRequiredService<PromptManager>(),
                p.GetRequiredService<LogService>()));

        services.AddSingleton<ICommand, DictationControlCommand>();

        services.AddSingleton<IVoiceService>(p =>
            new VoiceService(
                p.GetRequiredService<LogService>(),
                p.GetRequiredService<ISpeechRecognitionService>(),
                p.GetRequiredService<ISpeechSynthesisService>(),
                p.GetRequiredService<CallDetector>(),
                p.GetRequiredService<Mind>(),
                p.GetRequiredService<UserModelService>(),
                p.GetRequiredService<ILlamaService>(),
                p.GetRequiredService<PromptManager>(),
                p.GetRequiredService<IWorkSessionManager>(),
                p.GetRequiredService<DictationSession>(),
                p.GetService<LexiconService>()));

        services.AddSingleton<IVisionService, VisionService>();

        services.AddSingleton<ICameraService>(p =>
            new CameraService(
                p.GetRequiredService<LogService>(),
                p.GetRequiredService<IVisionService>(),
                p.GetRequiredService<Mind>(),
                p.GetRequiredService<IEventBus>()));

        services.AddSingleton<ProjectDocumentationService>(p =>
            new ProjectDocumentationService(
                p.GetRequiredService<ProjectManager>(),
                p.GetRequiredService<ILlamaService>(),
                p.GetRequiredService<LogService>(),
                p.GetRequiredService<IMemory>(),
                p.GetRequiredService<PromptManager>(),
                p.GetRequiredService<IntelligentLlamaParser>()));

        string agnesApiKey = config.Agnes.ApiKey;
        string agnesBaseUrl = config.Agnes.BaseUrl;

        if (!string.IsNullOrEmpty(agnesApiKey))
        {
            services.AddSingleton<IAgnesVideoService>(p =>
                new AgnesVideoService(
                    agnesApiKey,
                    agnesBaseUrl ?? "https://apihub.agnes-ai.com",
                    p.GetRequiredService<LogService>()));
        }
        else
        {
            services.AddSingleton<IAgnesVideoService,
                MockAgnesVideoService>();
        }

        services.AddSingleton<ITaskService, TaskService>();
        services.AddSingleton<ISettingsService, SettingsService>();

        services.AddSingleton<MainWindowViewModel>(p =>
            new MainWindowViewModel(
                p.GetRequiredService<IFileService>(),
                p.GetRequiredService<IAiService>(),
                p.GetRequiredService<TextVectorizer>(),
                p.GetRequiredService<ProjectManager>(),
                p.GetRequiredService<ISearchService>(),
                p.GetRequiredService<ILlamaService>(),
                p.GetRequiredService<LogService>(),
                p.GetRequiredService<CodeGenerator>(),
                p.GetRequiredService<PromptManager>(),
                p.GetRequiredService<IVisionService>(),
                p.GetRequiredService<CallDetector>(),
                p.GetRequiredService<IVoiceService>(),
                p.GetRequiredService<ICameraService>(),
                p.GetRequiredService<ITaskService>(),
                p.GetRequiredService<Mind>(),
                p.GetRequiredService<IntelligentLlamaParser>(),
                p.GetRequiredService<ISettingsService>(),
                p.GetRequiredService<IMemory>(),
                p.GetRequiredService<ISpeechSynthesisService>(),
                p.GetRequiredService<WebSearchService>(),
                p.GetRequiredService<ProjectDocumentationService>(),
                p.GetRequiredService<IEntityManager>(),
                p.GetRequiredService<IFilePickerService>(),
                p.GetRequiredService<IAgnesVideoService>(),
                p.GetRequiredService<IMessengerService>(),
                p.GetService<ResourceMonitor>(),
                p.GetService<IEventBus>(),
                p.GetService<BrainMindBridge>(),
                p.GetRequiredService<AssistantApp.Infrastructure.Services.SelfTestService>()));

        services.AddSingleton<ICommand, CaptureScreenCommand>();

        services.AddSingleton<AssistantApp.Infrastructure.Learning.ProgramLearningService>(p =>
            new AssistantApp.Infrastructure.Learning.ProgramLearningService(
                p.GetRequiredService<CommandRegistry>(),
                p.GetRequiredService<SkillLibrary>(),
                p.GetRequiredService<IVisionService>(),
                p.GetRequiredService<ILlamaService>(),
                p.GetRequiredService<TextVectorizer>(),
                p.GetRequiredService<WindowInventory>(),
                p.GetRequiredService<LogService>()));

        services.AddSingleton<ICommand>(p =>
            new LearnGuiProgramCommand(
                p.GetRequiredService<AssistantApp.Infrastructure.Learning.ProgramLearningService>()));

        services.AddSingleton<MainWindow>();
    }

    // ============================================================
    //  ПОДПИСКА НА RESOURCE POLICY
    // ============================================================
    private void SubscribeToResourcePolicy(LogService log)
    {
        try
        {
            var resourceMonitor =
                Services.GetRequiredService<ResourceMonitor>();
            var cameraSvc = Services.GetRequiredService<ICameraService>();
            var voiceSvc = Services.GetRequiredService<IVoiceService>();

            if (cameraSvc is IAdaptive camAdaptive)
            {
                resourceMonitor.OnPolicyChanged +=
                    camAdaptive.ApplyResourcePolicy;
                log.Log(LogLevel.Info,
                    "[App-DI] CameraService подписан на ResourcePolicy.");
            }

            if (voiceSvc is IAdaptive voiceAdaptive)
            {
                resourceMonitor.OnPolicyChanged +=
                    voiceAdaptive.ApplyResourcePolicy;
                log.Log(LogLevel.Info,
                    "[App-DI] VoiceService подписан на ResourcePolicy.");
            }

            var initialPolicy = resourceMonitor.GetCurrentPolicy();

            if (cameraSvc is IAdaptive camInit)
                camInit.ApplyResourcePolicy(initialPolicy);

            if (voiceSvc is IAdaptive voiceInit)
                voiceInit.ApplyResourcePolicy(initialPolicy);

            log.Log(LogLevel.Info,
                $"[App-DI] Начальная политика: {initialPolicy}");
        }
        catch (Exception ex)
        {
            log.Log(LogLevel.Warning,
                $"[App-DI] ResourcePolicy: {ex.Message}");
        }
    }

    // ============================================================
    //  SHUTDOWN HANDLER
    // ============================================================
    private void SetupShutdownHandler(
        MainWindowViewModel mainVm,
        LogService log)
    {
        mainVm.OnShutdownRequested = async () =>
        {
            log.Log(LogLevel.Info,
                "[App-Shutdown] ═══ Начало graceful shutdown ═══");

            var shutdownSw = Stopwatch.StartNew();

            if (_heavyInitTask != null && !_heavyInitTask.IsCompleted)
            {
                try
                {
                    log.Log(LogLevel.Info,
                        "[App-Shutdown] 0/6 Ожидание фоновой инициализации " +
                        "(макс 10 сек)...");

                    await _heavyInitTask
                        .WaitAsync(TimeSpan.FromSeconds(10))
                        .ConfigureAwait(false);

                    log.Log(LogLevel.Info,
                        "[App-Shutdown] 0/6 Фоновая инициализация завершена.");
                }
                catch (TimeoutException)
                {
                    log.Log(LogLevel.Warning,
                        "[App-Shutdown] 0/6 Таймаут. Продолжаю shutdown.");
                }
                catch (Exception ex)
                {
                    log.Log(LogLevel.Warning,
                        $"[App-Shutdown] 0/6 Упало: {ex.Message}. " +
                        $"Продолжаю shutdown.");
                }
            }

            try
            {
                mainVm.StopListeningToMax();
                log.Log(LogLevel.Info,
                    "[App-Shutdown] 1/6 Мессенджер остановлен.");
            }
            catch (Exception ex)
            {
                log.Log(LogLevel.Warning,
                    $"[App-Shutdown] 1/6 Ошибка: {ex.Message}");
            }

            try
            {
                await mainVm.SaveAllModelsAsync().ConfigureAwait(false);
                log.Log(LogLevel.Info,
                    "[App-Shutdown] 2/6 Модели сохранены.");
            }
            catch (Exception ex)
            {
                log.Log(LogLevel.Warning,
                    $"[App-Shutdown] 2/6 Ошибка: {ex.Message}");
            }

            try
            {
                var bridge = Services.GetService<BrainMindBridge>();
                if (bridge != null)
                {
                    string brainDir = Path.Combine(
                        AppContext.BaseDirectory,
                        "AppState", "Brain");
                    await bridge.SaveAsync(brainDir).ConfigureAwait(false);
                    bridge.Stop();
                    log.Log(LogLevel.Info,
                        "[App-Shutdown] 2.5/6 Brain сохранён " +
                        $"(эпизодов: {bridge.EpisodesRecorded}).");
                }
            }
            catch (Exception ex)
            {
                log.Log(LogLevel.Warning,
                    $"[App-Shutdown] 2.5/6 Brain save: {ex.Message}");
            }

            try
            {
                mainVm.SaveSettingsOnExit();
                log.Log(LogLevel.Info,
                    "[App-Shutdown] 3/6 Настройки сохранены.");
            }
            catch (Exception ex)
            {
                log.Log(LogLevel.Warning,
                    $"[App-Shutdown] 3/6 Ошибка: {ex.Message}");
            }

            try
            {
                log.Log(LogLevel.Info,
                    "[App-Shutdown] 4/6 Остановка сервисов...");

                if (_coordinator != null)
                {
                    await _coordinator
                        .StopAllAsync(TimeSpan.FromSeconds(30))
                        .ConfigureAwait(false);
                }
                else
                {
                    log.Log(LogLevel.Info,
                        "[App-Shutdown] 4/6 Координатор не был создан.");
                }

                log.Log(LogLevel.Info,
                    "[App-Shutdown] 4/6 Сервисы остановлены.");
            }
            catch (Exception ex)
            {
                log.Log(LogLevel.Error,
                    $"[App-Shutdown] 4/6 Ошибка: {ex.Message}");
            }

            try
            {
                int trackedBefore = ChildProcessRegistry.Count;

                log.Log(LogLevel.Info,
                    $"[App-Shutdown] 5/6 Убийство оставшихся " +
                    $"дочерних процессов (было {trackedBefore})...");

                ChildProcessRegistry.KillAll(TimeSpan.FromSeconds(3));

                log.Log(LogLevel.Info,
                    "[App-Shutdown] 5/6 Все дочерние процессы убиты.");
            }
            catch (Exception ex)
            {
                log.Log(LogLevel.Warning,
                    $"[App-Shutdown] 5/6 Ошибка: {ex.Message}");
            }

            try
            {
                await mainVm.DisposeAsync().ConfigureAwait(false);
                log.Log(LogLevel.Info,
                    "[App-Shutdown] 6/6 ViewModel освобождена.");
            }
            catch (Exception ex)
            {
                log.Log(LogLevel.Warning,
                    $"[App-Shutdown] 6/6 Ошибка: {ex.Message}");
            }

            shutdownSw.Stop();

            log.Log(LogLevel.Info,
                $"[App-Shutdown] ═══ Завершено за " +
                $"{shutdownSw.ElapsedMilliseconds} мс ═══");
        };

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            bool shutdownInProgress = false;

            desktop.ShutdownRequested += async (s, e) =>
            {
                if (shutdownInProgress) return;

                e.Cancel = true;
                shutdownInProgress = true;

                log.Log(LogLevel.Info,
                    "[App-Shutdown] ShutdownRequested: запуск cleanup.");

                try
                {
                    if (mainVm.OnShutdownRequested is not null)
                        await mainVm.OnShutdownRequested();
                }
                catch (Exception ex)
                {
                    log.Log(LogLevel.Error,
                        $"[App-Shutdown] Cleanup упал: {ex}");
                }
                finally
                {
                    try
                    {
                        log.Log(LogLevel.Info,
                            "[App-Shutdown] Cleanup завершён. " +
                            "Вызываю Shutdown() повторно.");
                        Dispatcher.UIThread.Post(() =>
                        {
                            try { desktop.Shutdown(); }
                            catch (Exception ex)
                            {
                                log.Log(LogLevel.Error,
                                    $"[App-Shutdown] Shutdown() failed: {ex.Message}");
                            }
                        });
                    }
                    catch { }
                }
            };

            log.Log(LogLevel.Info,
                "[App-Shutdown] desktop.ShutdownRequested → " +
                "OnShutdownRequested подключён.");
        }
    }

    // ============================================================
    //  CRASH-WINDOW
    // ============================================================
    private void HandleStartupError(
        Exception ex,
        IClassicDesktopStyleApplicationLifetime desktop,
        LogService log)
    {
        try
        {
            string crashPath = Path.Combine(
                AppContext.BaseDirectory, "startup_crash.log");

            File.WriteAllText(crashPath,
                "═══════════════════════════════════════════════════\n" +
                $"Дата:       {Clock.Now:yyyy-MM-dd HH:mm:ss.fff}\n" +
                $"Тип:        {ex.GetType().FullName}\n" +
                $"Сообщение:  {ex.Message}\n" +
                "───────────────────────────────────────────────────\n" +
                "ПОЛНЫЙ СТЕКТРЕЙС:\n" +
                ex.StackTrace + "\n" +
                "───────────────────────────────────────────────────\n" +
                "ПОЛНОЕ ИСКЛЮЧЕНИЕ (с inner):\n" +
                ex + "\n" +
                "═══════════════════════════════════════════════════\n",
                new System.Text.UTF8Encoding(false));

            log.Log(LogLevel.Info,
                $"[App-Init] Crash-файл записан: {crashPath}");
        }
        catch (Exception writeEx)
        {
            log.Log(LogLevel.Warning,
                $"[App-Init] Не записать crash-файл: " +
                $"{writeEx.Message}");
        }

        log.Log(LogLevel.Error,
            $"[App-Init] ═══ КРИТИЧЕСКАЯ ОШИБКА ═══\n" +
            $"Тип: {ex.GetType().FullName}\n" +
            $"Сообщение: {ex.Message}\n" +
            $"───────── ПОЛНЫЙ СЕКТРЕЙС ─────────\n" +
            $"{ex}\n" +
            $"────────────────────────────────────");

        try
        {
            desktop.MainWindow = BuildCrashWindow(ex);
        }
        catch { }
    }

    private static Window BuildCrashWindow(Exception ex)
    {
        var textBox = new TextBox
        {
            Text = ex.ToString(),
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            FontFamily = new Avalonia.Media.FontFamily(
                "Consolas, Courier New, monospace"),
            FontSize = 12,
            Margin = new Thickness(12),
        };

        var copyButton = new Button
        {
            Content = "📋 Скопировать всё в буфер",
            Margin = new Thickness(12, 0, 12, 12),
            Padding = new Thickness(16, 8, 16, 8),
            HorizontalAlignment =
                Avalonia.Layout.HorizontalAlignment.Left,
        };

        copyButton.Click += async (_, _) =>
        {
            try
            {
                var topLevel = TopLevel.GetTopLevel(copyButton);
                if (topLevel?.Clipboard != null)
                {
                    await topLevel.Clipboard.SetTextAsync(
                        ex.ToString());
                    copyButton.Content = "✅ Скопировано!";
                }
            }
            catch
            {
                copyButton.Content = "❌ Не удалось скопировать";
            }
        };

        var openLogFolderButton = new Button
        {
            Content = "📂 Открыть папку с логами",
            Margin = new Thickness(12, 0, 12, 12),
            Padding = new Thickness(16, 8, 16, 8),
            HorizontalAlignment =
                Avalonia.Layout.HorizontalAlignment.Left,
        };

        openLogFolderButton.Click += (_, _) =>
        {
            try
            {
                string logsDir = Path.Combine(
                    AppContext.BaseDirectory, "logs");
                if (Directory.Exists(logsDir))
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = logsDir,
                        UseShellExecute = true,
                    });
                }
            }
            catch { }
        };

        var buttonsPanel = new StackPanel
        {
            Orientation = Avalonia.Layout.Orientation.Horizontal,
            Margin = new Thickness(0),
        };
        buttonsPanel.Children.Add(copyButton);
        buttonsPanel.Children.Add(openLogFolderButton);

        var title = new TextBlock
        {
            Text = "Ошибка запуска AssistantApp",
            FontSize = 18,
            FontWeight = Avalonia.Media.FontWeight.Bold,
            Margin = new Thickness(12, 12, 12, 4),
        };

        var hint = new TextBlock
        {
            Text = "Текст ниже можно выделить мышью и скопировать " +
                   "(Ctrl+A, Ctrl+C) или нажать кнопку ниже. Также " +
                   "полный стектрейс записан в startup_crash.log " +
                   "рядом с exe.",
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            Margin = new Thickness(12, 0, 12, 8),
            Opacity = 0.7,
        };

        var stack = new DockPanel { LastChildFill = true };

        DockPanel.SetDock(title, Dock.Top);
        DockPanel.SetDock(hint, Dock.Top);
        DockPanel.SetDock(buttonsPanel, Dock.Bottom);

        stack.Children.Add(title);
        stack.Children.Add(hint);
        stack.Children.Add(buttonsPanel);
        stack.Children.Add(new ScrollViewer { Content = textBox });

        return new Window
        {
            Title = "AssistantApp — ошибка запуска",
            Width = 900,
            Height = 650,
            Content = stack,
        };
    }

    // ============================================================
    //  ХЕЛПЕРЫ
    // ============================================================
    private static void RegisterManagedService<TService>(
        IServiceProvider services,
        ServiceCoordinator coordinator,
        string name,
        ServiceStartupPriority priority = ServiceStartupPriority.Normal)
        where TService : class
    {
        var log = LogService.Instance;

        try
        {
            var service = services.GetService<TService>();
            if (service is IManagedService managed)
            {
                coordinator.Register(managed, name, priority);
                log.Log(LogLevel.Debug,
                    $"[App-Coordinator] {name} зарегистрирован " +
                    $"(priority={priority}).");
            }
            else if (service == null)
            {
                log.Log(LogLevel.Debug,
                    $"[App-Coordinator] {name}: сервис не зарегистрирован.");
            }
            else
            {
                log.Log(LogLevel.Debug,
                    $"[App-Coordinator] {name}: не IManagedService, " +
                    $"пропуск.");
            }
        }
        catch (Exception ex)
        {
            log.Log(LogLevel.Warning,
                $"[App-Coordinator] Ошибка {name}: {ex.Message}");
        }
    }

    private string GetBotTokenFromConfig()
    {
        string configPath = Path.Combine(
            AppContext.BaseDirectory, "appsettings.json");
        if (!File.Exists(configPath)) return "";

        try
        {
            string json = File.ReadAllText(configPath);
            var options = new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
            };

            using var doc = JsonDocument.Parse(json, options);
            if (doc.RootElement.TryGetProperty("Messenger",
                out var messengerObj) &&
                messengerObj.TryGetProperty("BotToken",
                    out var tokenProp))
                return tokenProp.GetString() ?? "";

            return "";
        }
        catch { return ""; }
    }
}