using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace CopyManager;

internal sealed class Program : Application
{
    private readonly History history;
    private readonly History favorites;
    private ClipboardWorker worker = null!;
    private HistoryWindow window = null!;
    private Forms.NotifyIcon tray = null!;
    private HwndSource messages = null!;
    private uint lastClipboardSequence;
    private bool loaded, listenerRegistered, hotkeyRegistered, capturing, pasting, exiting;
    private nint pasteTarget;
    private nint foregroundHook;
    private bool pickerKeysRegistered;
    private readonly Native.WinEventCallback foregroundChanged;
    private static readonly (Key Key, uint Modifiers)[] pickerKeys =
    [
        (Key.Up, 0), (Key.Down, 0), (Key.Enter, Native.NoRepeat),
        (Key.Escape, Native.NoRepeat), (Key.Delete, Native.NoRepeat | Native.ModShift)
    ];
    private DateTime lastStorageNotice;
    private static readonly HttpClient updateClient = new();
    private readonly UpdateService updates = new(updateClient);
    private readonly string settingsDirectory;
    private DispatcherTimer? updateTimer;
    private bool checkingUpdates;
    private Version? announcedUpdate;
    private Program(string directory)
    {
        history = new History(directory);
        favorites = new History(Path.Combine(directory, "Favorites"), keepEntries: true);
        settingsDirectory = Path.GetDirectoryName(Path.GetFullPath(directory)) ?? directory;
        foregroundChanged = OnForegroundChanged;
    }

    [STAThread]
    private static void Main()
    {
        using var instance = new Mutex(true, @"Local\CopyManager.ClipboardHistory", out var first);
        if (!first)
            return;

        var directory = Environment.GetEnvironmentVariable("COPYMANAGER_HISTORY_DIR");
        if (string.IsNullOrWhiteSpace(directory))
        {
            directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "CopyManager", "History");
        }
        new Program(directory) { ShutdownMode = ShutdownMode.OnExplicitShutdown }.Run();
    }

    protected override async void OnStartup(StartupEventArgs args)
    {
        base.OnStartup(args);
        worker = new ClipboardWorker();
        window = new HistoryWindow();
        window.PasteRequested += Paste;
        window.RemoveRequested += Remove;
        window.FavoriteRequested += SetFavorite;
        window.Activated += (_, _) => ReleasePickerKeys();
        window.IsVisibleChanged += (_, _) =>
        {
            if (!window.IsVisible)
                StopWatchingPicker();
        };
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Открыть историю", null, (_, _) => Dispatcher.InvokeAsync(() => Open(0)));
        menu.Items.Add("Проверить обновления…", null, (_, _) => Dispatcher.InvokeAsync(() => CheckForUpdates(manual: true)));
        menu.Items.Add("Выход", null, (_, _) => Dispatcher.InvokeAsync(ExitFromTray));
        using var iconData = typeof(Program).Assembly.GetManifestResourceStream("CopyManager.TrayIcon")
            ?? throw new InvalidOperationException("The CopyManager icon is missing.");
        tray = new Forms.NotifyIcon
        {
            Text = "CopyManager · Ctrl+D",
            Icon = new System.Drawing.Icon(iconData, Forms.SystemInformation.SmallIconSize),
            ContextMenuStrip = menu,
            Visible = true
        };
        tray.MouseDoubleClick += (_, eventArgs) =>
        {
            if (eventArgs.Button == Forms.MouseButtons.Left)
                Dispatcher.InvokeAsync(() => Open(0));
        };

        messages = new HwndSource(new HwndSourceParameters("CopyManager message window") { WindowStyle = 0 });
        messages.AddHook(OnMessage);
        lastClipboardSequence = Native.GetClipboardSequenceNumber();
        listenerRegistered = Native.AddClipboardFormatListener(messages.Handle);
        hotkeyRegistered = Native.RegisterHotKey(messages.Handle, Native.HotkeyId, Native.NoRepeat | Native.ModControl, 0x44);
        if (!listenerRegistered)
            Notice("Windows не подключила отслеживание буфера. Перезапустите CopyManager.");
        if (!hotkeyRegistered)
        {
            tray.Text = "CopyManager · Ctrl+D недоступно";
            Notice("Ctrl+D недоступно. Историю можно открыть через значок в трее.");
        }

        var startup = await worker.Run(() =>
        {
            var loadedHistory = LoadStore(history);
            var loadedFavorites = LoadStore(favorites);
            return (History: history.Snapshot(), Favorites: favorites.Snapshot(), Saved: loadedHistory && loadedFavorites);
        });
        window.Update(startup.History);
        window.UpdateFavorites(startup.Favorites);
        if (!startup.Saved)
            StorageNotice();
        loaded = true;
        if (listenerRegistered && !exiting && lastClipboardSequence != Native.GetClipboardSequenceNumber())
            Capture();
        updateTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
        updateTimer.Tick += (_, _) =>
        {
            updateTimer.Interval = TimeSpan.FromHours(24);
            CheckForUpdates(manual: false);
        };
        updateTimer.Start();
    }

    private async void CheckForUpdates(bool manual)
    {
        if (checkingUpdates || exiting)
            return;
        checkingUpdates = true;
        try
        {
            var source = UpdateService.GetSource(settingsDirectory, AppContext.BaseDirectory);
            if (source is null)
            {
                if (manual)
                    Notice("Источник обновлений не настроен.");
                return;
            }

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var available = await updates.CheckAsync(source, UpdateService.InstalledVersion, timeout.Token);
            if (exiting)
                return;
            if (available is null)
            {
                if (manual)
                    Notice(source.IsFile ? "В локальном источнике нет более новой версии." : "Установлена последняя версия.");
            }
            else if (!manual)
            {
                if (announcedUpdate != available.Version)
                {
                    announcedUpdate = available.Version;
                    Notice($"Доступна версия {available.Version}. Откройте «Проверить обновления» в меню CopyManager.");
                }
            }
            else
            {
                var location = available.Destination.IsFile ? "папку с релизом" : "страницу релиза";
                if (MessageBox.Show($"Доступна версия {available.Version}. Открыть {location}?",
                        "CopyManager", MessageBoxButton.YesNo, MessageBoxImage.Information) == MessageBoxResult.Yes)
                {
                    var destination = available.Destination;
                    Process.Start(new ProcessStartInfo(destination.IsFile ? destination.LocalPath : destination.AbsoluteUri)
                    {
                        UseShellExecute = true
                    });
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException or
            JsonException or HttpRequestException or OperationCanceledException or Win32Exception)
        {
            if (manual && !exiting)
                Notice("Не удалось проверить обновления. Проверьте источник и подключение.");
        }
        finally
        {
            checkingUpdates = false;
        }
    }

    private nint OnMessage(nint handle, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == Native.ClipboardMessage)
        {
            if (loaded && !exiting)
                Dispatcher.InvokeAsync(Capture);
        }
        else if (message == Native.HotkeyMessage)
        {
            handled = true;
            if (wParam == Native.HotkeyId)
            {
                var target = Native.GetForegroundWindow();
                Dispatcher.InvokeAsync(() =>
                {
                    if (window.IsVisible)
                        window.Hide();
                    else
                        Open(target);
                });
            }
            else if (pickerKeysRegistered)
                Dispatcher.InvokeAsync(() => HandlePickerShortcut((Key)(int)wParam));
        }
        return 0;
    }

    private void Open(nint target)
    {
        if (pasting || exiting || (target != 0 && Native.GetForegroundWindow() != target))
            return;
        pasteTarget = target;
        if (target != 0)
        {
            foregroundHook = Native.WatchForeground(foregroundChanged);
            if (foregroundHook != 0)
            {
                pickerKeysRegistered = true;
                foreach (var (key, modifiers) in pickerKeys)
                    Native.RegisterHotKey(messages.Handle, (int)key, modifiers, (uint)KeyInterop.VirtualKeyFromKey(key));
            }
        }
        window.Open(target != 0);
        if (!window.IsVisible)
            StopWatchingPicker();
    }

    private void OnForegroundChanged(nint hook, uint type, nint handle, int objectId, int childId, uint threadId, uint time)
    {
        Dispatcher.InvokeAsync(() =>
        {
            if (window.IsVisible && !window.IsActive && Native.GetForegroundWindow() != pasteTarget)
                window.Hide();
        });
    }

    private void HandlePickerShortcut(Key key)
    {
        if (!pickerKeysRegistered || !window.IsVisible)
            return;
        if (Native.GetForegroundWindow() == pasteTarget)
            window.HandleNavigation(key, key == Key.Delete ? ModifierKeys.Shift : ModifierKeys.None);
        else
            window.Hide();
    }

    private void StopWatchingPicker()
    {
        ReleasePickerKeys();
        if (foregroundHook != 0)
        {
            Native.UnhookWinEvent(foregroundHook);
            foregroundHook = 0;
        }
    }

    private void ReleasePickerKeys()
    {
        if (!pickerKeysRegistered)
            return;
        pickerKeysRegistered = false;
        foreach (var (key, _) in pickerKeys)
            Native.UnregisterHotKey(messages.Handle, (int)key);
    }

    private async void Capture()
    {
        if (capturing || exiting)
            return;
        capturing = true;
        try
        {
            while (!exiting)
            {
                var sequence = Native.GetClipboardSequenceNumber();
                if (sequence == lastClipboardSequence)
                    break;
                lastClipboardSequence = sequence;
                try
                {
                    var result = await RetryClipboard(() =>
                    {
                        if (Native.GetClipboardSequenceNumber() != sequence)
                            return (Entries: (HistoryEntry[]?)null, Saved: true);
                        var capture = ClipboardWorker.Read();
                        if (capture is null || Native.GetClipboardSequenceNumber() != sequence)
                            return (Entries: (HistoryEntry[]?)null, Saved: true);
                        var (bytes, kind) = capture.Value;
                        var saved = history.Add(bytes, kind);
                        return (Entries: history.Snapshot(), Saved: saved);
                    });
                    if (result.Entries is not null)
                        window.Update(result.Entries);
                    if (!result.Saved && !exiting)
                        StorageNotice();
                }
                catch (Exception ex) when (ex is ExternalException or IOException or FormatException or
                    ArgumentException or NotSupportedException)
                {
                    // A locked or unsupported clipboard must not stop subsequent captures.
                }
            }
        }
        finally
        {
            capturing = false;
        }
    }

    private async Task<T> RetryClipboard<T>(Func<T> action)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return await worker.Run(action);
            }
            catch (Exception ex) when (attempt < 5 && ClipboardWorker.IsClipboardBusy(ex) && !exiting)
            {
                await Task.Delay(20 * (attempt + 1));
            }
        }
    }

    private async void Paste(HistoryEntry entry)
    {
        if (pasting || exiting)
            return;
        pasting = true;
        var target = pasteTarget;
        var pickerHadFocus = window.IsActive;
        window.Hide();
        if (pickerHadFocus && target != 0 && Native.IsWindow(target))
            Native.SetForegroundWindow(target);

        try
        {
            var sequence = await RetryClipboard(() => ClipboardWorker.Set(entry));
            if (exiting)
                return;
            if (sequence == 0 || Native.GetClipboardSequenceNumber() != sequence)
            {
                Notice("Буфер обмена изменился. Выберите запись ещё раз.");
                return;
            }
            if (target == 0)
                return;

            for (var attempt = 0; attempt < 15 && Native.ModifiersDown(); attempt++)
                await Task.Delay(20);

            if (exiting)
                return;
            if (Native.GetClipboardSequenceNumber() != sequence)
                Notice("Буфер обмена изменился. Выберите запись ещё раз.");
            else if (Native.GetForegroundWindow() != target || Native.ModifiersDown() || !Native.SendPaste())
                Notice("Запись в буфере обмена. Вставьте её вручную через Ctrl+V.");
        }
        catch (Exception ex) when (ex is ExternalException or IOException or FormatException or
            ArgumentException or NotSupportedException)
        {
            if (!exiting)
                Notice("Не удалось записать данные в буфер обмена. Попробуйте ещё раз.");
        }
        finally
        {
            pasting = false;
        }
    }

    private static bool LoadStore(History store)
    {
        try
        {
            store.Load();
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private async void Remove(HistoryEntry entry, bool fromFavorites)
    {
        if (exiting)
            return;
        if (fromFavorites)
        {
            SetFavorite(entry, false);
            return;
        }
        var result = await worker.Run(() => (Removed: history.Remove(entry), Entries: history.Snapshot()));
        window.Update(result.Entries);
        if (!result.Removed && !exiting)
            Notice("Не удалось удалить запись с диска.");
    }

    private async void SetFavorite(HistoryEntry entry, bool keep)
    {
        if (exiting)
            return;
        try
        {
            var result = await worker.Run(() =>
            {
                var saved = keep ? favorites.Contains(entry) || favorites.Add(entry.Payload, entry.Kind) :
                    favorites.Remove(entry);
                return (Saved: saved, Entries: favorites.Snapshot());
            });
            window.UpdateFavorites(result.Entries);
            if (!result.Saved && !exiting)
                Notice(keep ? "Не удалось сохранить запись в избранном." : "Не удалось удалить запись из избранного.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (!exiting)
                Notice("Не удалось прочитать запись для избранного.");
        }
    }

    private void StorageNotice()
    {
        if (DateTime.UtcNow - lastStorageNotice < TimeSpan.FromMinutes(1))
            return;
        lastStorageNotice = DateTime.UtcNow;
        Notice("Не удалось обновить историю на диске. Проверьте доступ к папке истории.");
    }

    private void Notice(string text) => tray.ShowBalloonTip(4000, "CopyManager", text, Forms.ToolTipIcon.Info);

    private async void ExitFromTray()
    {
        if (exiting)
            return;
        exiting = true;
        window.Hide();
        await Task.WhenAny(worker.Run(() => true), Task.Delay(1200));
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs args)
    {
        updateTimer?.Stop();
        StopWatchingPicker();
        if (hotkeyRegistered)
            Native.UnregisterHotKey(messages.Handle, Native.HotkeyId);
        if (listenerRegistered)
            Native.RemoveClipboardFormatListener(messages.Handle);
        messages?.Dispose();
        if (tray is not null)
        {
            var icon = tray.Icon;
            tray.Visible = false;
            tray.ContextMenuStrip?.Dispose();
            tray.Dispose();
            icon?.Dispose();
        }
        worker?.Dispose();
        base.OnExit(args);
    }
}
