using Microsoft.Extensions.DependencyInjection;
using Rosterithm.AI.Hardware;
using Rosterithm.AI.Inference;
using Rosterithm.AI.Interpretation;
using Rosterithm.AI.Models;
using Rosterithm.Application.AI;
using Rosterithm.Application.Documents;
using Rosterithm.Application.Scheduling;
using Rosterithm.Application.Settings;
using Rosterithm.Desktop.Localization;
using Rosterithm.Desktop.Services;
using Rosterithm.Desktop.ViewModels;
using Rosterithm.Infrastructure.Documents;
using Rosterithm.Infrastructure.Settings;
using Rosterithm.Infrastructure.Storage;
using Rosterithm.Scheduling.Optimization;

namespace Rosterithm.Desktop;

public static class CompositionRoot
{
    public static ServiceProvider Build()
    {
        var services = new ServiceCollection();

        services.AddSingleton<AppDataPaths>();
        services.AddSingleton<ISystemCapabilities, SystemCapabilitiesProbe>();
        services.AddSingleton<IAppSettingsStore, JsonAppSettingsStore>();
        services.AddSingleton<IRecentDocumentsStore, JsonRecentDocumentsStore>();
        services.AddSingleton<AppSettingsService>();
        services.AddSingleton<RecentDocumentsService>();
        services.AddSingleton<AppThemeService>();
        services.AddSingleton<IColorPickerService, WpfColorPickerService>();
        services.AddSingleton<IDocumentStore, SqliteDocumentStore>();
        services.AddSingleton<DocumentWorkspace>();
        services.AddSingleton<IScheduleOptimizer, CpSatScheduleOptimizer>();
        services.AddSingleton<ScheduleCalculationService>();
        services.AddSingleton<ModelDownloadService>();
        services.AddSingleton<IInferenceEngine, LlamaInferenceEngine>();
        services.AddSingleton<IScheduleDescriptionInterpreter, QwenScheduleInterpreter>();
        services.AddSingleton<IScheduleCommandInterpreter, QwenScheduleCommandInterpreter>();
        services.AddSingleton<IScheduleDescriptionWriter, QwenScheduleDescriptionWriter>();
        services.AddSingleton<IScheduleDiagnosisInterpreter, QwenScheduleDiagnosisInterpreter>();
        services.AddSingleton<IScheduleCommandHelpInterpreter, QwenScheduleCommandHelpInterpreter>();
        services.AddSingleton<ScheduleDiagnosisService>();
        services.AddSingleton<AiScheduleGenerationService>();
        services.AddSingleton<AiScheduleCommandService>();
        services.AddSingleton<ScheduleDescriptionService>();
        services.AddSingleton(_ => LocalizationService.Instance);
        services.AddSingleton<IFileDialogService, WpfFileDialogService>();
        services.AddSingleton<IUserDialogService, WpfUserDialogService>();
        services.AddSingleton<ISettingsDialogService, WpfSettingsDialogService>();
        services.AddSingleton<IScheduleDialogService, WpfScheduleDialogService>();
        services.AddSingleton<IEmployeeDialogService, WpfEmployeeDialogService>();
        services.AddSingleton<MainViewModel>();
        services.AddSingleton<MainWindow>();
        services.AddTransient<SettingsViewModel>();
        services.AddTransient<EmployeeManagementViewModel>();

        return services.BuildServiceProvider();
    }
}
