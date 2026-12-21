using System.ComponentModel;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using Rosterithm.Desktop.Localization;
using Rosterithm.Desktop.Services;
using Rosterithm.Desktop.ViewModels;
using Rosterithm.Desktop.Views;

namespace Rosterithm.Desktop;

public partial class MainWindow : Window
{
    private static readonly Dictionary<int, DataTemplate> DayCellTemplates = new();

    private readonly AppThemeService _themeService;
    private string _scheduleLayoutKey = string.Empty;
    private bool _allowClose;
    private bool _closingInProgress;

    public MainWindow(MainViewModel viewModel, AppThemeService themeService)
    {
        _themeService = themeService;
        InitializeComponent();
        DataContext = viewModel;
        viewModel.Schedule.LayoutChanged += Schedule_LayoutChanged;
        themeService.AppearanceChanged += Theme_AppearanceChanged;
        Loaded += MainWindow_Loaded;
        Closed += MainWindow_Closed;
    }

    private void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        BuildScheduleColumns();
    }

    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        if (DataContext is MainViewModel viewModel)
        {
            viewModel.RefreshRecentDocumentsAvailability();
        }
    }

    private void MainWindow_Closed(object? sender, EventArgs e)
    {
        _themeService.AppearanceChanged -= Theme_AppearanceChanged;
        if (DataContext is MainViewModel viewModel)
        {
            viewModel.Schedule.LayoutChanged -= Schedule_LayoutChanged;
        }
    }

    private void Theme_AppearanceChanged(object? sender, EventArgs e)
    {
        if (Dispatcher.CheckAccess())
        {
            BuildScheduleColumns();
        }
        else
        {
            _ = Dispatcher.BeginInvoke(new Action(BuildScheduleColumns));
        }
    }

    private void Schedule_LayoutChanged(object? sender, EventArgs e)
    {
        if (Dispatcher.CheckAccess())
        {
            BuildScheduleColumns();
        }
        else
        {
            _ = Dispatcher.BeginInvoke(new Action(BuildScheduleColumns));
        }
    }

    private void BuildScheduleColumns()
    {
        if (DataContext is not MainViewModel viewModel)
        {
            return;
        }

        var schedule = viewModel.Schedule;
        var localization = LocalizationService.Instance;
        var appearance = _themeService.CurrentAppearance;
        var layoutKey = BuildScheduleLayoutKey(schedule, localization, appearance);
        if (string.Equals(layoutKey, _scheduleLayoutKey, StringComparison.Ordinal) && ScheduleGrid.Columns.Count > 0)
        {
            return;
        }

        var borderBrush = (Brush)FindResource("BorderBrush");
        var secondaryBrush = (Brush)FindResource("SecondaryTextBrush");
        var primaryBrush = (Brush)FindResource("PrimaryTextBrush");
        var accentBrush = (Brush)FindResource("AccentBrush");
        var captionFontSize = (double)FindResource("FontSizeCaption");
        var bodyFontSize = (double)FindResource("FontSizeBody");

        ScheduleGrid.Columns.Clear();

        var cellStyle = CreateCellStyle(accentBrush, primaryBrush);
        var employeeTemplate = (DataTemplate)FindResource("EmployeeCellTemplate");
        var employeeColumn = new DataGridTemplateColumn
        {
            Header = localization["ScheduleGridEmployeeHeader"],
            CellTemplate = employeeTemplate,
            Width = new DataGridLength(appearance.EmployeeColumnWidth),
            CanUserResize = false,
            CellStyle = cellStyle,
            HeaderStyle = CreateHeaderStyle(
                _themeService.HeaderBackgroundColor,
                primaryBrush,
                borderBrush,
                HorizontalAlignment.Left
            ),
        };
        ScheduleGrid.Columns.Add(employeeColumn);

        for (var index = 0; index < schedule.DayHeaders.Count; index++)
        {
            var header = schedule.DayHeaders[index];
            var headerPanel = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
            headerPanel.Children.Add(
                new TextBlock
                {
                    Text = header.Weekday,
                    FontSize = captionFontSize,
                    Foreground = secondaryBrush,
                    HorizontalAlignment = HorizontalAlignment.Center,
                }
            );
            headerPanel.Children.Add(
                new TextBlock
                {
                    Text = header.Day.ToString(),
                    FontSize = bodyFontSize,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = primaryBrush,
                    HorizontalAlignment = HorizontalAlignment.Center,
                }
            );

            var dayColumn = new DataGridTemplateColumn
            {
                Header = headerPanel,
                CellTemplate = BuildDayCellTemplate(index),
                Width = new DataGridLength(appearance.DayColumnWidth),
                CanUserResize = false,
                CellStyle = cellStyle,
                HeaderStyle = CreateHeaderStyle(
                    appearance.HighlightWeekends && header.IsWeekend
                        ? _themeService.HeaderWeekendBackgroundColor
                        : _themeService.HeaderBackgroundColor,
                    primaryBrush,
                    borderBrush,
                    HorizontalAlignment.Center
                ),
            };
            ScheduleGrid.Columns.Add(dayColumn);
        }

        _scheduleLayoutKey = layoutKey;
    }

    private static string BuildScheduleLayoutKey(
        SchedulePanelViewModel schedule,
        LocalizationService localization,
        Rosterithm.Application.Settings.AppearanceSettings appearance
    )
    {
        var builder = new StringBuilder();
        builder
            .Append(appearance)
            .Append('|')
            .Append(localization.Culture.Name)
            .Append('|')
            .Append(localization["ScheduleGridEmployeeHeader"]);
        foreach (var header in schedule.DayHeaders)
        {
            builder
                .Append('|')
                .Append(header.Day)
                .Append(':')
                .Append(header.Weekday)
                .Append(':')
                .Append(header.IsWeekend ? '1' : '0');
        }

        return builder.ToString();
    }

    private Style CreateCellStyle(Brush accentBrush, Brush primaryBrush)
    {
        var zero = (Thickness)FindResource("ThicknessZero");
        var thin = (Thickness)FindResource("BorderThicknessThin");
        var style = new Style(typeof(DataGridCell));
        style.Setters.Add(new Setter(FocusVisualStyleProperty, null));
        style.Setters.Add(new Setter(BackgroundProperty, Brushes.Transparent));
        style.Setters.Add(new Setter(BorderThicknessProperty, zero));
        style.Setters.Add(new Setter(PaddingProperty, (Thickness)FindResource("DataGridCellPadding")));
        style.Setters.Add(new Setter(HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
        style.Setters.Add(new Setter(VerticalContentAlignmentProperty, VerticalAlignment.Stretch));
        style.Setters.Add(new Setter(ForegroundProperty, primaryBrush));

        var selectedTrigger = new Trigger { Property = DataGridCell.IsSelectedProperty, Value = true };
        selectedTrigger.Setters.Add(new Setter(BackgroundProperty, Brushes.Transparent));
        selectedTrigger.Setters.Add(new Setter(BorderBrushProperty, accentBrush));
        selectedTrigger.Setters.Add(new Setter(BorderThicknessProperty, thin));
        selectedTrigger.Setters.Add(new Setter(ForegroundProperty, primaryBrush));
        style.Triggers.Add(selectedTrigger);

        var focusedTrigger = new Trigger { Property = IsKeyboardFocusWithinProperty, Value = true };
        focusedTrigger.Setters.Add(new Setter(BorderBrushProperty, accentBrush));
        focusedTrigger.Setters.Add(new Setter(BorderThicknessProperty, thin));
        style.Triggers.Add(focusedTrigger);
        return style;
    }

    private Style CreateHeaderStyle(
        Color background,
        Brush foreground,
        Brush borderBrush,
        HorizontalAlignment alignment
    )
    {
        var style = new Style(typeof(DataGridColumnHeader));
        style.Setters.Add(new Setter(BackgroundProperty, new SolidColorBrush(background)));
        style.Setters.Add(new Setter(ForegroundProperty, foreground));
        style.Setters.Add(new Setter(BorderBrushProperty, borderBrush));
        style.Setters.Add(
            new Setter(BorderThicknessProperty, (Thickness)FindResource("DataGridHeaderBorderThickness"))
        );
        style.Setters.Add(new Setter(PaddingProperty, (Thickness)FindResource("DataGridHeaderPadding")));
        style.Setters.Add(new Setter(HorizontalContentAlignmentProperty, alignment));
        return style;
    }

    private static DataTemplate BuildDayCellTemplate(int dayIndex)
    {
        lock (DayCellTemplates)
        {
            if (DayCellTemplates.TryGetValue(dayIndex, out var cached))
            {
                return cached;
            }

            var xaml = $$"""
                <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                              xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
                    <Button Style="{DynamicResource ScheduleCellButtonStyle}"
                            Command="{Binding EditCellCommand}"
                            CommandParameter="{Binding Cells[{{dayIndex}}]}"
                            Background="{Binding Cells[{{dayIndex}}].Background}"
                            BorderBrush="{Binding Cells[{{dayIndex}}].BorderBrush}"
                            BorderThickness="{Binding Cells[{{dayIndex}}].BorderThickness}"
                            ToolTip="{Binding Cells[{{dayIndex}}].ToolTipText}">
                        <TextBlock Text="{Binding Cells[{{dayIndex}}].Text}"
                                   Foreground="{Binding Cells[{{dayIndex}}].Foreground}"
                                   FontSize="{Binding Cells[{{dayIndex}}].FontSize}"
                                   TextWrapping="Wrap"
                                   TextAlignment="Center" />
                    </Button>
                </DataTemplate>
                """;
            var template = (DataTemplate)XamlReader.Parse(xaml);
            DayCellTemplates[dayIndex] = template;
            return template;
        }
    }

    private void ScheduleGrid_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.Space) || Keyboard.Modifiers != ModifierKeys.None)
        {
            return;
        }

        var currentCell = ScheduleGrid.CurrentCell;
        if (!currentCell.IsValid || currentCell.Item is not ScheduleRowViewModel row || currentCell.Column is null)
        {
            return;
        }

        var dayIndex = currentCell.Column.DisplayIndex - 1;
        if (dayIndex < 0 || dayIndex >= row.Cells.Count)
        {
            return;
        }

        var cell = row.Cells[dayIndex];
        if (!row.EditCellCommand.CanExecute(cell))
        {
            return;
        }

        row.EditCellCommand.Execute(cell);
        e.Handled = true;
    }

    private void AboutButton_Click(object sender, RoutedEventArgs e)
    {
        var window = new AboutWindow { Owner = this };
        window.ShowDialog();
    }

    private void DocumentInfoButton_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel viewModel || !viewModel.HasDocument)
        {
            return;
        }

        var window = new DocumentInfoWindow(
            viewModel.FilePath,
            viewModel.CollectiveName,
            viewModel.SchemaVersionText,
            viewModel.CreatedText,
            viewModel.UpdatedText,
            viewModel.SavedStateText
        )
        {
            Owner = this,
        };
        window.ShowDialog();
    }

    private async void MainWindow_Closing(object? sender, CancelEventArgs e)
    {
        if (_allowClose)
        {
            return;
        }

        e.Cancel = true;
        if (_closingInProgress || DataContext is not MainViewModel viewModel)
        {
            return;
        }

        _closingInProgress = true;
        bool allowClose;
        try
        {
            allowClose = await viewModel.PrepareForShutdownAsync();
        }
        finally
        {
            _closingInProgress = false;
        }

        if (allowClose)
        {
            _allowClose = true;
            _ = Dispatcher.BeginInvoke(new Action(Close));
        }
    }
}
