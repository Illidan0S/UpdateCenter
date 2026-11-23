using System.Windows;
using System.Windows.Controls;
using UpdateCenter.Models;
using UpdateCenter.Services;
namespace UpdateCenter;
public partial class MainWindow
{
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
