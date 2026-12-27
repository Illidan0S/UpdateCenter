using System.ComponentModel;
using System.Windows.Data;
using System.Windows;
using System.Windows.Controls;
using UpdateCenter.Models;
using UpdateCenter.Services;
namespace UpdateCenter;
public partial class MainWindow
{
    private int _navigationVersion;
    private bool _preparingSummary;

    private void InitializeUpdateGroups()
    {
        // Group the same eligible items used by the consent flow. Keep both data and
        // controls bound to each original UpdateItem, including after a filter change.
        var groups = new PropertyGroupDescription(nameof(UpdateItem.NeedsIndividualSelection));
        groups.SortDescriptions.Add(new SortDescription(nameof(CollectionViewGroup.Name), ListSortDirection.Ascending));
        _viewModel.ManagedUpdatesView.GroupDescriptions.Add(groups);
        UpdatesGrid.SizeChanged += UpdateGridSizeChanged;
        BlockedUpdatesGrid.SizeChanged += UpdateGridSizeChanged;
        ApplyUpdateColumns();
        _viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(_viewModel.HasHiddenSelection))
                ArrangeSelectionFooter();
        };
    }

    private void AdvancedUpdates_Click(object sender, RoutedEventArgs e) => ApplyUpdateColumns();

    private void ApplyUpdateColumns()
    {
        CloseUpdateStatus();
        var advanced = AdvancedUpdates.IsChecked == true;
        ArrangeSelectionFooter();
        foreach (var grid in new[] { UpdatesGrid, BlockedUpdatesGrid })
        {
            grid.Tag = advanced;
            foreach (var column in grid.Columns)
            {
                if (column.SortMemberPath is "PriorityLabel" or "AvailableVersion" or "Size")
                    column.Visibility = advanced ? Visibility.Visible : Visibility.Collapsed;
                if (column.SortMemberPath == "Name")
                {
                    column.MinWidth = advanced ? 190 : 275;
                    column.Width = new DataGridLength(advanced ? 2.2 : 3.8, DataGridLengthUnitType.Star);
                }
                if (column.SortMemberPath == "Status")
                    column.Width = new DataGridLength(1.8, DataGridLengthUnitType.Star);
            }
            FitCompactColumns(grid);
        }
    }

    private void UpdateGridSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged) FitCompactColumns((DataGrid)sender);
    }

    private void FitCompactColumns(DataGrid grid)
    {
        // With grouped data already loaded before navigation, WPF may leave both
        // star columns at their minimum until the next resize. Split the real
        // viewport once it is available, reserving room for status and its link.
        if (AdvancedUpdates.IsChecked == true || grid.ActualWidth <= 0 || grid.Columns.Count < 2) return;
        // Reserve the grouped row inset and whole-pixel rounding at 125% DPI.
        var available = Math.Floor(grid.ActualWidth - grid.Columns[0].MinWidth - 10);
        var status = Math.Clamp(Math.Round(available * .32), 235, 330);
        grid.Columns[1].Width = new DataGridLength(Math.Max(grid.Columns[1].MinWidth, available - status));
        grid.Columns[^1].Width = new DataGridLength(status);
    }

    private void ArrangeSelectionFooter()
    {
        bool stacked = ActualWidth < 1200 || _viewModel.HasHiddenSelection;
        var dock = AdvancedUpdates.IsChecked == true || ActualWidth < 1110 ? Dock.Bottom : Dock.Right;
        if (!Equals(Resources["UpdateActionsDock"], dock)) Resources["UpdateActionsDock"] = dock;
        UpdatesHeaderTitle.Visibility = ActualWidth < 900 ? Visibility.Collapsed : Visibility.Visible;
        UpdatesFooterSecondRow.Height = stacked ? GridLength.Auto : new GridLength(0);
        Grid.SetRow(UpdatesFooterRight, stacked ? 1 : 0);
        Grid.SetColumn(UpdatesFooterRight, stacked ? 0 : 2);
        Grid.SetColumnSpan(UpdatesFooterRight, stacked ? 3 : 1);
        UpdatesFooterRight.Margin = stacked ? new Thickness(0, 8, 0, 0) : new Thickness(0);
        VisibleUpdatesText.Visibility = stacked ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ShowHidden_Click(object sender, RoutedEventArgs e)
    {
        var item = _viewModel.RevealSelection();
        if (item == null || !UpdatesGrid.Items.Contains(item)) return;
        UpdatesGrid.SelectedItem = item;
        UpdatesGrid.ScrollIntoView(item, UpdatesGrid.Columns[0]);
        UpdatesGrid.Focus();
    }

    private async void ReleaseNotes_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: UpdateItem item } anchor) await UpdateReleaseNotes.OpenAsync(item, anchor);
    }
    private void UpdateSelection_Changed(object sender, RoutedEventArgs e)
    {
        if (sender is CheckBox { IsLoaded: true } box) UiMotion.Reveal(box);
    }

    private async void ChooseCopy_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: UpdateItem item } ||
            _viewModel.IsBusy || !_viewModel.Updates.Contains(item) || !item.HasCopyChoices) return;
        var dialog = new WinGetCopyWindow(item) { Owner = this };
        if (dialog.ShowDialog() == true && dialog.ConfirmedCopy is { } choice)
            await _viewModel.SelectCopyAsync(item, choice);
    }
}
