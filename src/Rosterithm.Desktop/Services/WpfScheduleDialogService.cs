using System.Windows;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using Rosterithm.Application.AI;
using Rosterithm.Application.Documents;
using Rosterithm.Application.Scheduling;
using Rosterithm.Application.Settings;
using Rosterithm.Desktop.Localization;
using Rosterithm.Desktop.ViewModels;
using Rosterithm.Desktop.Views;

namespace Rosterithm.Desktop.Services;

public sealed class WpfScheduleDialogService : IScheduleDialogService
{
    private readonly LocalizationService _localization;
    private readonly IServiceProvider _services;

    public WpfScheduleDialogService(LocalizationService localization, IServiceProvider services)
    {
        _localization = localization;
        _services = services;
    }

    public NewPeriodRequest? ShowNewPeriod(int defaultYear, int defaultMonth)
    {
        var viewModel = new NewPeriodViewModel(defaultYear, defaultMonth, _localization);
        var window = new NewPeriodWindow { DataContext = viewModel };
        AttachOwner(window);
        viewModel.CloseRequested += (_, _) => CloseDialog(window);
        window.ShowDialog();
        return viewModel.Result;
    }

    public AssignmentEditResult ShowAssignment(AssignmentEditContext context)
    {
        var viewModel = new AssignmentEditViewModel(context, _localization);
        var window = new AssignmentEditWindow { DataContext = viewModel };
        AttachOwner(window);
        viewModel.CloseRequested += (_, _) => CloseDialog(window);
        window.ShowDialog();
        return viewModel.Result;
    }

    public PeriodSettingsResult? ShowPeriodSettings(PeriodSettingsContext context)
    {
        var viewModel = new PeriodSettingsViewModel(
            context,
            _localization,
            _services.GetRequiredService<IFileDialogService>(),
            _services.GetRequiredService<IUserDialogService>()
        );
        var window = new PeriodSettingsWindow { DataContext = viewModel };
        AttachOwner(window);
        viewModel.CloseRequested += (_, _) => CloseDialog(window);
        window.ShowDialog();
        return viewModel.Result;
    }

    public PlanningSettingsResult? ShowPlanningSettings(PlanningSettingsContext context)
    {
        var viewModel = new PlanningSettingsViewModel(
            context,
            _localization,
            _services.GetRequiredService<IFileDialogService>(),
            _services.GetRequiredService<IUserDialogService>()
        );
        var window = new PlanningSettingsWindow { DataContext = viewModel };
        AttachOwner(window);
        viewModel.CloseRequested += (_, _) => CloseDialog(window);
        window.ShowDialog();
        return viewModel.Result;
    }

    public AiGenerationOutcome? ShowAiGeneration(int defaultYear, int defaultMonth)
    {
        var viewModel = ActivatorUtilities.CreateInstance<AiGenerationViewModel>(_services, defaultYear, defaultMonth);
        var window = new AiGenerationWindow { DataContext = viewModel };
        AttachOwner(window);
        viewModel.CloseRequested += (_, _) => CloseDialog(window);
        window.Closing += (_, e) =>
        {
            if (viewModel.IsBusy)
            {
                e.Cancel = true;
                viewModel.RequestClose();
            }
        };
        InitializeAfterFirstRender(window, viewModel.Initialize);
        try
        {
            window.ShowDialog();
            return viewModel.Outcome;
        }
        finally
        {
            viewModel.Dispose();
        }
    }

    public RegenerationRequest? ShowRegeneration(RegenerationDialogContext context)
    {
        var viewModel = new RegenerationViewModel(context, _localization);
        var window = new RegenerationWindow { DataContext = viewModel };
        AttachOwner(window);
        viewModel.CloseRequested += (_, _) => CloseDialog(window);
        window.ShowDialog();
        return viewModel.Result;
    }

    public AiCommandApplyOutcome? ShowAiCommand(Guid periodId, Guid versionId)
    {
        var viewModel = ActivatorUtilities.CreateInstance<AiCommandViewModel>(_services, periodId, versionId);
        var window = new AiCommandWindow { DataContext = viewModel };
        AttachOwner(window);
        viewModel.CloseRequested += (_, _) => CloseDialog(window);
        window.Closing += (_, e) =>
        {
            if (viewModel.IsBusy)
            {
                e.Cancel = true;
                viewModel.RequestClose();
            }
        };
        _ = viewModel.InitializeAsync();
        try
        {
            window.ShowDialog();
            return viewModel.Outcome;
        }
        finally
        {
            viewModel.Dispose();
        }
    }

    public CalculationResultFollowUp ShowCalculationResult(CalculationResultDialogContext context)
    {
        var viewModel = ActivatorUtilities.CreateInstance<CalculationResultViewModel>(_services, context);
        var window = new CalculationResultWindow { DataContext = viewModel };
        AttachOwner(window, preferActiveWindow: true);
        viewModel.CloseRequested += (_, _) => CloseDialog(window);
        try
        {
            window.ShowDialog();
            return viewModel.Result;
        }
        finally
        {
            viewModel.Dispose();
        }
    }

    public void ShowScheduleDescription(ScheduleDescriptionDialogContext context)
    {
        var viewModel = ActivatorUtilities.CreateInstance<ScheduleDescriptionViewModel>(_services, context);
        var window = new ScheduleDescriptionWindow { DataContext = viewModel };
        AttachOwner(window);
        viewModel.CloseRequested += (_, _) => CloseDialog(window);
        window.Closing += (_, e) =>
        {
            if (viewModel.IsGenerating)
            {
                e.Cancel = true;
                viewModel.RequestClose();
            }
        };
        _ = viewModel.InitializeAsync();
        try
        {
            window.ShowDialog();
        }
        finally
        {
            viewModel.Dispose();
        }
    }

    public void ShowScheduleExport(ScheduleExportDialogContext context)
    {
        var viewModel = ActivatorUtilities.CreateInstance<ScheduleExportViewModel>(_services, context);
        var window = new ScheduleExportWindow { DataContext = viewModel };
        AttachOwner(window);
        viewModel.CloseRequested += (_, _) => CloseDialog(window);
        window.Closing += (_, e) =>
        {
            if (viewModel.IsExporting)
            {
                e.Cancel = true;
            }
        };
        window.ShowDialog();
    }

    public ExportPalette? ShowScheduleExportColors(ExportPalette palette)
    {
        var viewModel = new ScheduleExportColorsViewModel(
            palette,
            _localization,
            _services.GetRequiredService<IColorPickerService>()
        );
        var window = new ScheduleExportColorsWindow { DataContext = viewModel };
        AttachOwner(window, preferActiveWindow: true);
        viewModel.CloseRequested += (_, _) => CloseDialog(window);
        window.ShowDialog();
        return viewModel.Result;
    }

    public void ShowVersionCompare(VersionCompareContext context)
    {
        var workspace = _services.GetRequiredService<DocumentWorkspace>();
        var viewModel = new VersionCompareViewModel(workspace, _localization, context);
        var window = new VersionCompareWindow { DataContext = viewModel };
        AttachOwner(window);
        viewModel.CloseRequested += (_, _) => CloseDialog(window);
        _ = viewModel.InitializeAsync();
        window.ShowDialog();
    }

    private static void InitializeAfterFirstRender(Window window, Action initialize)
    {
        var started = false;
        void OnContentRendered(object? sender, EventArgs e)
        {
            if (started)
            {
                return;
            }

            started = true;
            window.ContentRendered -= OnContentRendered;
            window.Dispatcher.BeginInvoke(
                DispatcherPriority.ApplicationIdle,
                new Action(() =>
                {
                    if (window.IsLoaded)
                    {
                        initialize();
                    }
                })
            );
        }

        window.ContentRendered += OnContentRendered;
    }

    private static void AttachOwner(Window window, bool preferActiveWindow = false)
    {
        Window? owner = null;
        if (preferActiveWindow)
        {
            owner = System
                .Windows.Application.Current?.Windows.OfType<Window>()
                .FirstOrDefault(candidate =>
                    candidate.IsActive && candidate.IsVisible && !ReferenceEquals(candidate, window)
                );
        }

        owner ??= System.Windows.Application.Current?.MainWindow;
        if (owner is { IsVisible: true })
        {
            window.Owner = owner;
        }
    }

    private static void CloseDialog(Window window)
    {
        try
        {
            window.DialogResult = true;
        }
        catch (InvalidOperationException)
        {
            window.Close();
        }
    }
}
