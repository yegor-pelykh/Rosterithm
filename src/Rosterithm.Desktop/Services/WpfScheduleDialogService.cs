using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using Rosterithm.Application.AI;
using Rosterithm.Application.Documents;
using Rosterithm.Application.Scheduling;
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
        var viewModel = new PeriodSettingsViewModel(context, _localization);
        var window = new PeriodSettingsWindow { DataContext = viewModel };
        AttachOwner(window);
        viewModel.CloseRequested += (_, _) => CloseDialog(window);
        window.ShowDialog();
        return viewModel.Result;
    }

    public Rosterithm.Domain.Planning.PlanningConfig? ShowPlanningSettings(
        int year,
        int month,
        Rosterithm.Domain.Planning.PlanningConfig config,
        IReadOnlyList<Rosterithm.Domain.Scheduling.VersionEmployee> roster
    )
    {
        var viewModel = new PlanningSettingsViewModel(year, month, config, roster, _localization);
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
        viewModel.Initialize();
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

    public ScheduleDescriptionOutcome? ShowScheduleDescription(ScheduleDescriptionDialogContext context)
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
            return viewModel.Outcome;
        }
        finally
        {
            viewModel.Dispose();
        }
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

    private static void AttachOwner(Window window)
    {
        var owner = System.Windows.Application.Current?.MainWindow;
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
