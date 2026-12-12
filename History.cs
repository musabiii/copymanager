using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows.Media.Imaging;

namespace CopyManager;

internal enum HistoryKind { Text, Image, NamedImage, Files }

internal sealed class HistoryEntry
{
    private byte[]? payload;
    internal string? FilePath { get; set; }
    internal byte[] Payload => payload ?? File.ReadAllBytes(FilePath!);
    internal int PayloadLength { get; }
    internal HistoryKind Kind { get; }
    internal int ImageOffset { get; }
    internal string[]? Files { get; }
    internal string Hash { get; }
    internal DateTime Created { get; }
    internal string? Text { get; }
    public BitmapSource? Thumbnail { get; }
    public string Title { get; }
    public string Details { get; }
    public string HoverDetails => Files is { Length: > 1 } ? string.Join("\n", Files.Select(FileName)) : Details;
    public bool IsFileList => Files is not null;
    public string Time => Created.ToLocalTime().ToString("dd.MM · HH:mm");
    public string ShortTime
    {
        get
        {
            var local = Created.ToLocalTime();
            return local.Date == DateTime.Today ? local.ToString("HH:mm") : local.ToString("dd.MM");
        }
    }

    internal HistoryEntry(byte[] payload, HistoryKind kind, DateTime created)
    {
        this.payload = payload;
        PayloadLength = payload.Length;
        Kind = kind;
        Created = created;
        Hash = Convert.ToHexString(SHA256.HashData(payload));
        if (kind == HistoryKind.Files)
        {
            Files = JsonSerializer.Deserialize<string[]>(payload);
            if (Files is not { Length: > 0 } || Files.Any(path => string.IsNullOrEmpty(path) || !Path.IsPathFullyQualified(path)))
                throw new FormatException("Invalid clipboard file list.");
            Title = Files.Length == 1 ? FileName(Files[0]) : FileCount(Files.Length);
            Details = string.Join("\n", Files.Take(6).Select(FileName));
            if (Files.Length > 6)
                Details += $"\n… ещё {Files.Length - 6}";
        }
        else if (kind is HistoryKind.Image or HistoryKind.NamedImage)
        {
            Title = "Изображение";
            if (kind == HistoryKind.NamedImage)
            {
                if (payload.Length < sizeof(int))
                    throw new FormatException("Missing image filename.");
                var nameLength = BinaryPrimitives.ReadInt32LittleEndian(payload);
                if (nameLength <= 0 || nameLength > History.MaxFileNameBytes || nameLength > payload.Length - sizeof(int))
                    throw new FormatException("Invalid image filename.");
                ImageOffset = sizeof(int) + nameLength;
                Title = Encoding.UTF8.GetString(payload, sizeof(int), nameLength);
            }
            var size = ImageCodec.GetSize(payload.AsSpan(ImageOffset));
            Thumbnail = ImageCodec.DecodePng(payload, size.Width >= size.Height ? 160 : 0,
                size.Height > size.Width ? 160 : 0, ImageOffset);
            Details = $"{size.Width} × {size.Height} пикс.";
        }
        else
        {
            Text = Encoding.UTF8.GetString(payload);
            var snippet = Text[..Math.Min(Text.Length, 200)];
            Title = Regex.Replace(snippet, @"\s+", " ").Trim();
            if (Title.Length == 0)
                Title = "Пробельный текст";
            else if (snippet.Length < Text.Length)
                Title += "…";
            Details = $"Текст · {Text.Length:N0} симв.";
        }
    }

    internal void ReleaseSavedPayload() => payload = null;

    internal bool Matches(string query) =>
        Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        Details.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        (Text?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false) ||
        (Files?.Any(file => FileName(file).Contains(query, StringComparison.OrdinalIgnoreCase)) ?? false);

    internal static string FileName(string path) =>
        Path.GetFileName(Path.TrimEndingDirectorySeparator(path)) is { Length: > 0 } name ? name : path;

    private static string FileCount(int count)
    {
        var noun = count % 100 is >= 11 and <= 14 ? "файлов" : (count % 10) switch
        {
            1 => "файл",
            2 or 3 or 4 => "файла",
            _ => "файлов"
        };
        return $"{count} {noun}";
    }
}

internal sealed class History(string directory, bool keepEntries = false)
{
    internal const int MaxEntryBytes = 24 * 1024 * 1024;
    internal const int MaxTextBytes = 2 * 1024 * 1024;
    internal const int MaxFileNameBytes = 1024;
    internal const int MaxEntries = 100;
    internal const long MaxTotalBytes = 128L * 1024 * 1024;
    private readonly List<HistoryEntry> entries = [];

    internal HistoryEntry[] Snapshot() => entries.ToArray();

    internal bool Contains(HistoryEntry entry) => Find(entry) is not null;

    internal void Load()
    {
        Directory.CreateDirectory(directory);
        foreach (var temp in Directory.EnumerateFiles(directory, "*.tmp"))
            File.Delete(temp);

        var known = new HashSet<(string Hash, HistoryKind Kind)>();
        long totalBytes = 0;
        foreach (var path in Directory.EnumerateFiles(directory).OrderDescending(StringComparer.Ordinal))
        {
            var name = Path.GetFileNameWithoutExtension(path);
            var extension = Path.GetExtension(path);
            var kind = extension switch
            {
                ".txt" => HistoryKind.Text,
                ".png" => HistoryKind.Image,
                ".image" => HistoryKind.NamedImage,
                ".files" => HistoryKind.Files,
                _ => (HistoryKind?)null
            };
            if (kind is null || name.Length != 84 || name[19] != '-' ||
                !long.TryParse(name.AsSpan(0, 19), NumberStyles.None, CultureInfo.InvariantCulture, out var ticks) ||
                ticks < 0 || ticks > DateTime.MaxValue.Ticks)
                continue;

            var limit = kind switch
            {
                HistoryKind.Image => MaxEntryBytes,
                HistoryKind.NamedImage => MaxEntryBytes + MaxFileNameBytes + sizeof(int),
                _ => MaxTextBytes
            };
            var size = new FileInfo(path).Length;
            if ((!keepEntries && (entries.Count == MaxEntries || totalBytes + size > MaxTotalBytes)) ||
                size <= 0 || size > limit || known.Contains((name[20..], kind.Value)))
            {
                File.Delete(path);
                continue;
            }

            try
            {
                var entry = new HistoryEntry(File.ReadAllBytes(path), kind.Value, new DateTime(ticks, DateTimeKind.Utc));
                if (!name.AsSpan(20).SequenceEqual(entry.Hash))
                    continue;

                entry.FilePath = path;
                if (keepEntries)
                    entry.ReleaseSavedPayload();
                known.Add((entry.Hash, kind.Value));
                entries.Add(entry);
                totalBytes += size;
            }
            catch (Exception ex) when (ex is IOException or FormatException or JsonException or ArgumentException or
                NotSupportedException or System.Runtime.InteropServices.COMException)
            {
                // Skip an unreadable entry and continue loading the rest.
            }
        }
    }

    internal bool Add(byte[] payload, HistoryKind kind)
    {
        var now = DateTime.UtcNow;
        if (entries.Count > 0 && now <= entries[0].Created)
            now = entries[0].Created.AddTicks(1);
        var entry = new HistoryEntry(payload, kind, now);
        var previous = Find(entry);
        var saved = true;
        try
        {
            Directory.CreateDirectory(directory);
            var extension = kind switch
            {
                HistoryKind.Text => ".txt",
                HistoryKind.Image => ".png",
                HistoryKind.NamedImage => ".image",
                HistoryKind.Files => ".files",
                _ => throw new ArgumentOutOfRangeException(nameof(kind))
            };
            var path = Path.Combine(directory, $"{now.Ticks:D19}-{entry.Hash}{extension}");
            var temp = Path.ChangeExtension(path, ".tmp");
            File.WriteAllBytes(temp, payload);
            File.Move(temp, path, overwrite: true);
            entry.FilePath = path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (keepEntries)
                return false;
            saved = false;
        }

        if (previous is not null)
        {
            // Preserve the last saved copy when writing the new timestamp fails.
            entry.FilePath ??= previous.FilePath;
            if (entry.FilePath != previous.FilePath)
                saved &= DeleteFile(previous);
            entries.Remove(previous);
        }

        entries.Insert(0, entry);
        if (keepEntries)
        {
            entry.ReleaseSavedPayload();
            return saved;
        }

        long totalBytes = entries.Sum(item => (long)item.PayloadLength);
        while (entries.Count > MaxEntries || totalBytes > MaxTotalBytes)
        {
            var oldest = entries[^1];
            saved &= DeleteFile(oldest);
            totalBytes -= oldest.PayloadLength;
            entries.RemoveAt(entries.Count - 1);
        }
        return saved;
    }

    internal bool Remove(HistoryEntry entry)
    {
        var current = Find(entry);
        if (current is null)
            return true;
        if (!DeleteFile(current))
            return false;
        entries.Remove(current);
        return true;
    }

    private HistoryEntry? Find(HistoryEntry entry) =>
        entries.Find(item => item.Kind == entry.Kind && item.Hash == entry.Hash);

    private static bool DeleteFile(HistoryEntry entry)
    {
        try
        {
            if (entry.FilePath is not null)
                File.Delete(entry.FilePath);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
