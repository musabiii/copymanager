using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;

namespace CopyManager;

public partial class HistoryWindow : Window
{
    private HistoryEntry[] history = [];
    private HistoryEntry[] favorites = [];
    private HashSet<(HistoryKind Kind, string Hash)> favoriteKeys = [];
    private bool loading = true;
    private bool keepTargetFocus;
    private nint windowHandle;
    internal event Action<HistoryEntry>? PasteRequested;
    internal event Action<HistoryEntry, bool>? RemoveRequested;
    internal event Action<HistoryEntry, bool>? FavoriteRequested;

    public HistoryWindow() => InitializeComponent();

    internal void Update(HistoryEntry[] entries)
    {
        history = entries;
        loading = false;
        if (IsVisible && FavoritesTab.IsChecked != true)
            Filter(keepSelection: true);
    }

    internal void UpdateFavorites(HistoryEntry[] entries)
    {
        favorites = entries;
        favoriteKeys = entries.Select(entry => (entry.Kind, entry.Hash)).ToHashSet();
        if (IsVisible && FavoritesTab.IsChecked == true)
            Filter(keepSelection: true);
        else
            UpdateActions();
    }

    internal void Open(bool canPaste)
    {
        SetKeepTargetFocus(canPaste);
        ShowActivated = !keepTargetFocus;
        Search.Clear();
        PasteButton.Content = canPaste ? "Вставить  ↵" : "Скопировать  ↵";
        Filter(keepSelection: false);
        Show();
        if (!keepTargetFocus)
        {
            Activate();
            Search.Focus();
        }
    }

    protected override void OnSourceInitialized(EventArgs args)
    {
        base.OnSourceInitialized(args);
        var source = (HwndSource)PresentationSource.FromVisual(this)!;
        windowHandle = source.Handle;
        Native.SetPassiveWindow(windowHandle, keepTargetFocus);
        source.AddHook(OnNativeMessage);
    }

    private void SetKeepTargetFocus(bool keep)
    {
        keepTargetFocus = keep;
        if (windowHandle != 0)
            Native.SetPassiveWindow(windowHandle, keep);
    }

    private nint OnNativeMessage(nint handle, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message != Native.MouseActivateMessage || !keepTargetFocus)
            return 0;
        handled = true;
        return Native.MouseDoNotActivate;
    }

    private void OnPreviewGotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs args)
    {
        if (keepTargetFocus)
            args.Handled = true;
    }

    private void OnSearchClick(object sender, MouseButtonEventArgs args)
    {
        if (!keepTargetFocus)
            return;
        SetKeepTargetFocus(false);
        if (Activate())
            Search.Focus();
        else
            SetKeepTargetFocus(true);
    }

    private void Filter(bool keepSelection)
    {
        var old = keepSelection ? Entries.SelectedItem as HistoryEntry : null;
        var query = Search.Text.Trim();
        var showingFavorites = FavoritesTab.IsChecked == true;
        var source = showingFavorites ? favorites : history;
        var filtered = query.Length == 0 ? source : source.Where(entry => entry.Matches(query)).ToArray();
        Entries.ItemsSource = filtered;
        Entries.SelectedIndex = old is null ? 0 :
            Array.FindIndex(filtered, entry => entry.Kind == old.Kind && entry.Hash == old.Hash);
        if (Entries.SelectedIndex < 0 && filtered.Length > 0)
            Entries.SelectedIndex = 0;
        if (Entries.SelectedItem is not null)
            Entries.ScrollIntoView(Entries.SelectedItem);
        SearchHint.Visibility = Search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        Count.Text = filtered.Length == source.Length ? $"Всего {source.Length}" : $"{filtered.Length} из {source.Length}";
        Shortcuts.Text = showingFavorites ? "↑ ↓ выбор  ·  Shift+Del убрать из избранного" : "↑ ↓ выбор  ·  Shift+Del удалить";
        Empty.Visibility = filtered.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        Empty.Text = loading ? "Загрузка…" : query.Length > 0 ? "Ничего не найдено" :
            showingFavorites ? "Выберите запись в истории и нажмите ☆, чтобы сохранить её." :
            "Здесь появятся скопированные записи.";
        UpdateActions();
    }

    private void OnSearchChanged(object sender, TextChangedEventArgs args)
    {
        if (Entries is not null)
            Filter(keepSelection: false);
    }

    private void OnTabChanged(object sender, RoutedEventArgs args)
    {
        if (Count is not null)
            Filter(keepSelection: false);
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs args) => UpdateActions();

    private void UpdateActions()
    {
        if (FavoriteButton is null || Entries is null)
            return;

        var selected = Entries.SelectedItem as HistoryEntry;
        var saved = selected is not null && favoriteKeys.Contains((selected.Kind, selected.Hash));
        PasteButton.IsEnabled = selected is not null;
        FavoriteButton.IsEnabled = selected is not null;
        FavoriteButton.Content = saved ? "★" : "☆";
        var name = saved ? "Убрать из избранного" : "Добавить в избранное";
        FavoriteButton.ToolTip = name;
        AutomationProperties.SetName(FavoriteButton, name);
    }

    private void OnKeyDown(object sender, KeyEventArgs args)
    {
        if (args.Key != Key.Enter || Keyboard.FocusedElement is not ButtonBase)
            args.Handled = HandleNavigation(args.Key, Keyboard.Modifiers);
    }

    internal bool HandleNavigation(Key key, ModifierKeys modifiers)
    {
        if (key == Key.Escape)
            Hide();
        else if (key == Key.Enter)
            RequestPaste();
        else if (key == Key.Delete && modifiers == ModifierKeys.Shift)
        {
            if (Entries.SelectedItem is HistoryEntry entry)
                RemoveRequested?.Invoke(entry, FavoritesTab.IsChecked == true);
        }
        else if (key is Key.Up or Key.Down && Entries.Items.Count > 0)
        {
            var delta = key == Key.Up ? -1 : 1;
            Entries.SelectedIndex = Math.Clamp(Entries.SelectedIndex + delta, 0, Entries.Items.Count - 1);
            Entries.ScrollIntoView(Entries.SelectedItem);
        }
        else
            return false;

        return true;
    }

    private void OnListClick(object sender, MouseButtonEventArgs args)
    {
        if (!keepTargetFocus || EntryFrom(args) is not { } entry)
            return;

        Entries.SelectedItem = entry;
        args.Handled = true;
        if (args.ClickCount == 2)
            PasteRequested?.Invoke(entry);
    }

    private HistoryEntry? EntryFrom(MouseButtonEventArgs args) =>
        args.OriginalSource is DependencyObject source &&
        ItemsControl.ContainerFromElement(Entries, source) is ListBoxItem row ? row.DataContext as HistoryEntry : null;

    private void OnDoubleClick(object sender, MouseButtonEventArgs args)
    {
        if (!keepTargetFocus && args.ChangedButton == MouseButton.Left && EntryFrom(args) is { } entry)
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
    private void OnToggleFavorite(object sender, RoutedEventArgs args)
    {
        if (Entries.SelectedItem is HistoryEntry entry)
            FavoriteRequested?.Invoke(entry, !favoriteKeys.Contains((entry.Kind, entry.Hash)));
    }

    private void OnDismiss(object sender, RoutedEventArgs args) => Hide();
    private void OnDeactivated(object? sender, EventArgs args) => Hide();
}
