using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace CopyManager;

public partial class HistoryWindow : Window
{
    private HistoryEntry[] history = [];
    private bool loading = true;
    internal event Action<HistoryEntry>? PasteRequested;
    internal event Action<HistoryEntry>? RemoveRequested;

    public HistoryWindow() => InitializeComponent();

    internal void Update(HistoryEntry[] entries)
    {
        history = entries;
        loading = false;
        if (IsVisible)
            Filter(keepSelection: true);
    }

    internal void Open(bool canPaste)
    {
        Search.Clear();
        PasteButton.Content = canPaste ? "Вставить  ↵" : "Скопировать  ↵";
        Filter(keepSelection: false);
        Show();
        Activate();
        Search.Focus();
    }

    private void Filter(bool keepSelection)
    {
        var old = keepSelection ? Entries.SelectedItem as HistoryEntry : null;
        var query = Search.Text.Trim();
        var filtered = query.Length == 0 ? history : history.Where(entry => entry.Matches(query)).ToArray();
        Entries.ItemsSource = filtered;
        Entries.SelectedIndex = old is null ? 0 :
            Array.FindIndex(filtered, entry => entry.Kind == old.Kind && entry.Hash == old.Hash);
        if (Entries.SelectedIndex < 0 && filtered.Length > 0)
            Entries.SelectedIndex = 0;
        if (Entries.SelectedItem is not null)
            Entries.ScrollIntoView(Entries.SelectedItem);
        SearchHint.Visibility = Search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        Count.Text = filtered.Length == history.Length ? $"Всего {history.Length}" : $"{filtered.Length} из {history.Length}";
        Empty.Visibility = filtered.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        Empty.Text = loading ? "Загрузка истории…" : query.Length > 0 ?
            "Ничего не найдено" : "Здесь появятся скопированные тексты и изображения.";
    }

    private void OnSearchChanged(object sender, TextChangedEventArgs args)
    {
        if (Entries is not null)
            Filter(keepSelection: false);
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs args)
    {
        if (PasteButton is not null)
            PasteButton.IsEnabled = Entries.SelectedItem is not null;
    }

    private void OnKeyDown(object sender, KeyEventArgs args)
    {
        if (args.Key == Key.Escape)
            Hide();
        else if (args.Key == Key.Enter && Keyboard.FocusedElement is not Button)
            RequestPaste();
        else if (args.Key == Key.Delete && Keyboard.Modifiers == ModifierKeys.Shift)
        {
            if (Entries.SelectedItem is HistoryEntry entry)
                RemoveRequested?.Invoke(entry);
        }
        else if (args.Key is Key.Up or Key.Down && Entries.Items.Count > 0)
        {
            var delta = args.Key == Key.Up ? -1 : 1;
            Entries.SelectedIndex = Math.Clamp(Entries.SelectedIndex + delta, 0, Entries.Items.Count - 1);
            Entries.ScrollIntoView(Entries.SelectedItem);
        }
        else
            return;

        args.Handled = true;
    }

    private void OnDoubleClick(object sender, MouseButtonEventArgs args)
    {
        if (args.ChangedButton == MouseButton.Left && args.OriginalSource is DependencyObject source &&
            ItemsControl.ContainerFromElement(Entries, source) is ListBoxItem { DataContext: HistoryEntry entry })
            PasteRequested?.Invoke(entry);
    }

    private void OnRowToolTipOpened(object sender, RoutedEventArgs args)
    {
        if (sender is ToolTip { Content: ScrollViewer preview })
            preview.ScrollToTop();
    }

    private void OnRowMouseWheel(object sender, MouseWheelEventArgs args)
    {
        if (sender is Border
            {
                DataContext: HistoryEntry { Files.Length: > 1 },
                ToolTip: ToolTip { IsOpen: true, Content: ScrollViewer preview }
            } && preview.ScrollableHeight > 0)
        {
            preview.ScrollToVerticalOffset(preview.VerticalOffset - args.Delta / 3.0);
            args.Handled = true;
        }
    }

    private void RequestPaste()
    {
        if (Entries.SelectedItem is HistoryEntry entry)
            PasteRequested?.Invoke(entry);
    }

    private void OnPaste(object sender, RoutedEventArgs args) => RequestPaste();
    private void OnDismiss(object sender, RoutedEventArgs args) => Hide();
    private void OnDeactivated(object? sender, EventArgs args) => Hide();
}
