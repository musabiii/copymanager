using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace CopyManager;

internal sealed class ClipboardWorker : IDisposable
{
    private const string Png = "PNG";
    private const string OwnFormat = "CopyManager.PastedEntry";
    private readonly TaskCompletionSource<Dispatcher> ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Thread thread;

    internal ClipboardWorker()
    {
        thread = new Thread(() =>
        {
            ready.SetResult(Dispatcher.CurrentDispatcher);
            Dispatcher.Run();
        })
        { IsBackground = true, Name = "CopyManager clipboard" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    internal async Task<T> Run<T>(Func<T> work)
    {
        var dispatcher = await ready.Task.ConfigureAwait(false);
        return await dispatcher.InvokeAsync(work).Task.ConfigureAwait(false);
    }

    internal static (byte[] Bytes, HistoryKind Kind)? Read() => ReadData(Clipboard.GetDataObject());

    internal static (byte[] Bytes, HistoryKind Kind)? ReadData(IDataObject? data)
    {
        if (data is null || data.GetDataPresent(OwnFormat, false) ||
            data.GetDataPresent("ExcludeClipboardContentFromMonitorProcessing", false) ||
            IsHistoryDisabled(data.GetData("CanIncludeInClipboardHistory", false)))
            return null;

        if (data.GetDataPresent(DataFormats.FileDrop, false) &&
            data.GetData(DataFormats.FileDrop, false) is string[] files)
        {
            var paths = files.Where(path => !string.IsNullOrEmpty(path) && Path.IsPathFullyQualified(path)).ToArray();
            if (paths.Length > 0 && ReadFiles(paths) is { } fileCapture)
                return fileCapture;
        }

        if (data.GetDataPresent(Png, false))
        {
            var png = data.GetData(Png, false) switch
            {
                MemoryStream stream when stream.Length <= History.MaxEntryBytes => stream.ToArray(),
                byte[] bytes when bytes.Length <= History.MaxEntryBytes => bytes,
                _ => null
            };
            if (png is not null)
            {
                try
                {
                    ImageCodec.GetSize(png);
                    return (png, HistoryKind.Image);
                }
                catch (FormatException)
                {
                    // The source may also provide a usable standard bitmap.
                }
            }
        }

        if (data.GetDataPresent(DataFormats.Bitmap, true) &&
            data.GetData(DataFormats.Bitmap, true) is BitmapSource bitmap &&
            ImageCodec.Supports(bitmap.PixelWidth, bitmap.PixelHeight))
        {
            var encoded = ImageCodec.EncodePng(bitmap);
            if (encoded.Length <= History.MaxEntryBytes)
                return (encoded, HistoryKind.Image);
        }

        if (data.GetDataPresent(DataFormats.UnicodeText, true) &&
            data.GetData(DataFormats.UnicodeText, true) is string { Length: > 0 } text &&
            Encoding.UTF8.GetByteCount(text) <= History.MaxTextBytes)
            return (Encoding.UTF8.GetBytes(text), HistoryKind.Text);
        return null;
    }

    private static (byte[] Bytes, HistoryKind Kind)? ReadFiles(string[] paths)
    {
        if (paths.Length == 1)
        {
            var name = HistoryEntry.FileName(paths[0]);
            var nameLength = Encoding.UTF8.GetByteCount(name);
            if (nameLength <= History.MaxFileNameBytes && ImageCodec.ReadLocalImage(paths[0]) is { } png)
            {
                var payload = new byte[sizeof(int) + nameLength + png.Length];
                BinaryPrimitives.WriteInt32LittleEndian(payload, nameLength);
                Encoding.UTF8.GetBytes(name, payload.AsSpan(sizeof(int), nameLength));
                png.CopyTo(payload.AsSpan(sizeof(int) + nameLength));
                return (payload, HistoryKind.NamedImage);
            }
        }

        var files = JsonSerializer.SerializeToUtf8Bytes(paths);
        return files.Length <= History.MaxTextBytes ? (files, HistoryKind.Files) : null;
    }

    private static bool IsHistoryDisabled(object? value) => value switch
    {
        MemoryStream stream => IsZeroDword(stream.ToArray()),
        byte[] bytes => IsZeroDword(bytes),
        int number => number == 0,
        _ => false
    };

    private static bool IsZeroDword(ReadOnlySpan<byte> bytes) =>
        bytes.Length >= 4 && System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(bytes) == 0;

    internal static bool IsClipboardBusy(Exception error) => error is ExternalException
    {
        ErrorCode: unchecked((int)0x800401D0) or unchecked((int)0x800401D2) or unchecked((int)0x800401D4)
    };

    internal static uint Set(HistoryEntry entry)
    {
        var data = CreatePasteData(entry);
        Clipboard.SetDataObject(data, true);
        var sequence = Native.GetClipboardSequenceNumber();
        return Clipboard.GetDataObject()?.GetDataPresent(OwnFormat, false) == true ? sequence : 0;
    }

    internal static DataObject CreatePasteData(HistoryEntry entry)
    {
        var data = new DataObject();
        if (entry.Text is not null)
            data.SetText(entry.Text);
        else if (entry.Files is { } paths)
        {
            data.SetData(DataFormats.FileDrop, paths);
            data.SetData("Preferred DropEffect", new MemoryStream(new byte[] { 1, 0, 0, 0 }), false);
        }
        else
        {
            var payload = entry.Payload;
            data.SetImage(ImageCodec.DecodePng(payload, offset: entry.ImageOffset));
            data.SetData(Png, new MemoryStream(payload, entry.ImageOffset,
                payload.Length - entry.ImageOffset, writable: false), false);
        }
        data.SetData(OwnFormat, new MemoryStream(new byte[] { 1 }), false);
        return data;
    }

    public void Dispose()
    {
        if (ready.Task.IsCompletedSuccessfully)
            ready.Task.Result.BeginInvokeShutdown(DispatcherPriority.Background);
    }
}
