using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Windows;
using Slick.Models;

namespace Slick.Windows;

public partial class ActivityLogWindow : Window
{
    private readonly ObservableCollection<InputLogEntry> _logs;

    public ActivityLogWindow(ObservableCollection<InputLogEntry> logs)
    {
        InitializeComponent();
        _logs = logs;
        LogRows.ItemsSource = logs;
        logs.CollectionChanged += OnLogChanged;
        Closed += (_, _) => logs.CollectionChanged -= OnLogChanged;
        UpdateEmptyState();
    }

    private void OnLogChanged(object? sender, NotifyCollectionChangedEventArgs e) => UpdateEmptyState();

    private void UpdateEmptyState()
    {
        EmptyMessage.Visibility = _logs.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        LogRows.Visibility = _logs.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }
}
