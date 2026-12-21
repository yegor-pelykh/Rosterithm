using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using Rosterithm.Desktop.ViewModels;

namespace Rosterithm.Desktop.Views;

public partial class EmployeeManagementWindow : Window
{
    private Point _dragStartPoint;
    private EmployeeRowViewModel? _dragCandidate;
    private ListBoxItem? _highlightedItem;
    private DragPreviewAdorner? _dragAdorner;

    public EmployeeManagementWindow()
    {
        InitializeComponent();
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        if (DataContext is EmployeeManagementViewModel viewModel)
        {
            await viewModel.InitializeAsync();
        }
    }

    private void EmployeesList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _dragStartPoint = e.GetPosition(EmployeesList);
        _dragCandidate = FindEmployeeRow(e.OriginalSource as DependencyObject);
    }

    private void EmployeesList_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        _dragCandidate = null;
    }

    private void EmployeesList_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _dragCandidate is null)
        {
            return;
        }

        var position = e.GetPosition(EmployeesList);
        if (
            Math.Abs(position.X - _dragStartPoint.X) < SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(position.Y - _dragStartPoint.Y) < SystemParameters.MinimumVerticalDragDistance
        )
        {
            return;
        }

        var source = _dragCandidate;
        _dragCandidate = null;
        if (
            source.IsArchived
            || DataContext is not EmployeeManagementViewModel { IsNotBusy: true }
            || EmployeesList.ItemContainerGenerator.ContainerFromItem(source) is not ListBoxItem sourceItem
        )
        {
            return;
        }

        AdornerLayer? adornerLayer = null;
        try
        {
            sourceItem.Opacity = (double)FindResource("OpacityDisabled");
            var preview = CreateDragPreview(source, sourceItem.ActualWidth);
            adornerLayer = AdornerLayer.GetAdornerLayer(EmployeesList);
            if (adornerLayer is not null)
            {
                _dragAdorner = new DragPreviewAdorner(EmployeesList, preview);
                adornerLayer.Add(_dragAdorner);
                _dragAdorner.Move(_dragStartPoint);
            }

            DragDrop.DoDragDrop(
                EmployeesList,
                new DataObject(typeof(EmployeeRowViewModel), source),
                DragDropEffects.Move
            );
        }
        finally
        {
            sourceItem.ClearValue(UIElement.OpacityProperty);
            ClearDropHighlight();
            if (_dragAdorner is not null)
            {
                adornerLayer?.Remove(_dragAdorner);
                _dragAdorner = null;
            }
        }
    }

    private void EmployeesList_DragOver(object sender, DragEventArgs e)
    {
        _dragAdorner?.Move(e.GetPosition(EmployeesList));
        if (
            e.Data.GetData(typeof(EmployeeRowViewModel)) is not EmployeeRowViewModel source
            || DataContext is not EmployeeManagementViewModel viewModel
        )
        {
            ClearDropHighlight();
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }

        var target = ResolveDropTarget(e, viewModel);
        if (target is null || target.IsArchived || ReferenceEquals(source, target))
        {
            ClearDropHighlight();
            e.Effects = DragDropEffects.None;
        }
        else
        {
            SetDropHighlight(EmployeesList.ItemContainerGenerator.ContainerFromItem(target) as ListBoxItem);
            e.Effects = DragDropEffects.Move;
        }

        e.Handled = true;
    }

    private async void EmployeesList_Drop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        ClearDropHighlight();
        if (
            e.Data.GetData(typeof(EmployeeRowViewModel)) is not EmployeeRowViewModel source
            || DataContext is not EmployeeManagementViewModel viewModel
        )
        {
            return;
        }

        var target = ResolveDropTarget(e, viewModel);
        if (target is null || target.IsArchived || ReferenceEquals(source, target))
        {
            return;
        }

        await viewModel.MoveEmployeeAsync(source, target);
    }

    private EmployeeRowViewModel? ResolveDropTarget(DragEventArgs e, EmployeeManagementViewModel viewModel)
    {
        var directTarget = FindEmployeeRow(e.OriginalSource as DependencyObject);
        if (directTarget is not null)
        {
            return directTarget;
        }

        var position = e.GetPosition(EmployeesList);
        EmployeeRowViewModel? nearest = null;
        var nearestDistance = double.PositiveInfinity;
        foreach (var employee in viewModel.Employees)
        {
            if (EmployeesList.ItemContainerGenerator.ContainerFromItem(employee) is not ListBoxItem item)
            {
                continue;
            }

            var top = item.TranslatePoint(new Point(0, 0), EmployeesList).Y;
            var height = item.ActualHeight;
            if (position.Y >= top && position.Y <= top + height)
            {
                return employee;
            }

            var distance = Math.Abs(position.Y - (top + height / 2));
            if (distance < nearestDistance)
            {
                nearestDistance = distance;
                nearest = employee;
            }
        }

        return nearest;
    }

    private EmployeeRowViewModel? FindEmployeeRow(DependencyObject? source)
    {
        if (source is null)
        {
            return null;
        }

        return (ItemsControl.ContainerFromElement(EmployeesList, source) as ListBoxItem)?.DataContext
            as EmployeeRowViewModel;
    }

    private void SetDropHighlight(ListBoxItem? item)
    {
        if (ReferenceEquals(_highlightedItem, item))
        {
            return;
        }

        ClearDropHighlight();
        if (item is null)
        {
            return;
        }

        _highlightedItem = item;
        if (TryFindResource("SecondaryHoverBrush") is Brush background)
        {
            item.SetCurrentValue(Control.BackgroundProperty, background);
        }

        if (TryFindResource("AccentBrush") is Brush border)
        {
            item.SetCurrentValue(Control.BorderBrushProperty, border);
        }
    }

    private void ClearDropHighlight()
    {
        if (_highlightedItem is null)
        {
            return;
        }

        _highlightedItem.ClearValue(Control.BackgroundProperty);
        _highlightedItem.ClearValue(Control.BorderBrushProperty);
        _highlightedItem = null;
    }

    private FrameworkElement CreateDragPreview(EmployeeRowViewModel employee, double width)
    {
        var grid = new Grid { Margin = (Thickness)FindResource("DensePadding") };
        grid.ColumnDefinitions.Add(
            new ColumnDefinition { Width = new GridLength((double)FindResource("DragHandleWidth")) }
        );
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var handle = new TextBlock
        {
            Text = "≡",
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = (double)FindResource("FontSizeEmphasis"),
            Foreground = (Brush)FindResource("SecondaryTextBrush"),
        };
        grid.Children.Add(handle);

        var employeeInfo = new StackPanel
        {
            Margin = (Thickness)FindResource("SpacingLeft4Right12"),
            VerticalAlignment = VerticalAlignment.Center,
        };
        employeeInfo.Children.Add(
            new TextBlock
            {
                Text = employee.DisplayName,
                FontWeight = FontWeights.SemiBold,
                Foreground = (Brush)FindResource("PrimaryTextBrush"),
                TextTrimming = TextTrimming.CharacterEllipsis,
            }
        );
        employeeInfo.Children.Add(
            new TextBlock
            {
                Margin = (Thickness)FindResource("SpacingTop2"),
                Text = employee.Position,
                FontSize = (double)FindResource("FontSizeCaption"),
                Foreground = (Brush)FindResource("SecondaryTextBrush"),
                TextTrimming = TextTrimming.CharacterEllipsis,
            }
        );
        Grid.SetColumn(employeeInfo, 1);
        grid.Children.Add(employeeInfo);

        var status = new TextBlock
        {
            Text = employee.StatusText,
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = (double)FindResource("FontSizeCaption"),
            Foreground = (Brush)FindResource("SecondaryTextBrush"),
        };
        Grid.SetColumn(status, 2);
        grid.Children.Add(status);

        return new Border
        {
            Width = Math.Max((double)FindResource("DragPreviewMinWidth"), width),
            Background = (Brush)FindResource("SurfaceBrush"),
            BorderBrush = (Brush)FindResource("AccentBrush"),
            BorderThickness = (Thickness)FindResource("BorderThicknessThin"),
            CornerRadius = (CornerRadius)FindResource("CornerRadiusMedium"),
            Opacity = (double)FindResource("OpacityDragPreview"),
            IsHitTestVisible = false,
            Child = grid,
        };
    }

    private sealed class DragPreviewAdorner : Adorner
    {
        private readonly UIElement _preview;
        private Point _position;

        public DragPreviewAdorner(UIElement adornedElement, UIElement preview)
            : base(adornedElement)
        {
            _preview = preview;
            IsHitTestVisible = false;
            AddVisualChild(_preview);
        }

        public void Move(Point cursorPosition)
        {
            var offset = (double)FindResource("Spacing12");
            _position = new Point(cursorPosition.X + offset, cursorPosition.Y + offset);
            InvalidateArrange();
        }

        protected override int VisualChildrenCount => 1;

        protected override Visual GetVisualChild(int index) => _preview;

        protected override Size MeasureOverride(Size constraint)
        {
            _preview.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            return AdornedElement.RenderSize;
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            _preview.Arrange(new Rect(_position, _preview.DesiredSize));
            return finalSize;
        }
    }
}
