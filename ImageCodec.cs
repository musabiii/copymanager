using System;
using System.Buffers.Binary;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media.Imaging;

namespace CopyManager;

internal static class ImageCodec
{
    private const long MaxPixels = 32_000_000;

    internal static bool Supports(int width, int height) =>
        width > 0 && height > 0 && (long)width * height <= MaxPixels;

    internal static (int Width, int Height) GetSize(ReadOnlySpan<byte> png)
    {
        if (png.Length < 33 || !png[..8].SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) ||
            !png.Slice(12, 4).SequenceEqual("IHDR"u8))
            throw new FormatException("Invalid clipboard PNG.");

        var width = BinaryPrimitives.ReadInt32BigEndian(png[16..]);
        var height = BinaryPrimitives.ReadInt32BigEndian(png[20..]);
        if (!Supports(width, height))
            throw new FormatException("Clipboard image dimensions exceed the limit.");
        return (width, height);
    }

    internal static BitmapSource DecodePng(byte[] bytes, int width = 0, int height = 0, int offset = 0)
    {
        using var stream = new MemoryStream(bytes, offset, bytes.Length - offset, writable: false);
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.DecodePixelWidth = width;
        bitmap.DecodePixelHeight = height;
        bitmap.StreamSource = stream;
        bitmap.EndInit();
        bitmap.Freeze();
        return bitmap;
    }

    internal static byte[] EncodePng(BitmapSource bitmap)
    {
        using var stream = new MemoryStream();
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        encoder.Save(stream);
        return stream.ToArray();
    }

    internal static byte[]? ReadLocalImage(string path)
    {
        if (path.Length < 3 || !char.IsAsciiLetter(path[0]) || path[1] != ':' ||
            !Path.IsPathFullyQualified(path))
            return null;

        var extension = Path.GetExtension(path).ToLowerInvariant();
        if (extension is not (".png" or ".jpg" or ".jpeg" or ".jfif" or ".bmp" or ".gif" or ".tif" or ".tiff" or ".ico" or ".webp"))
            return null;

        try
        {
            if (new DriveInfo(path[..3]).DriveType is not (DriveType.Fixed or DriveType.Removable or DriveType.Ram))
                return null;

            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var length = file.Length;
            if (length <= 0 || length > History.MaxEntryBytes)
                return null;

            var bytes = new byte[(int)length];
            file.ReadExactly(bytes);
            if (extension == ".png")
            {
                GetSize(bytes);
                return bytes;
            }

            using var stream = new MemoryStream(bytes, writable: false);
            var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.None);
            if (decoder.Frames.Count == 0)
                return null;
            var frame = decoder.Frames[0];
            if (!Supports(frame.PixelWidth, frame.PixelHeight))
                return null;

            var png = EncodePng(frame);
            return png.Length <= History.MaxEntryBytes ? png : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException or
            NotSupportedException or ArgumentException or ExternalException)
        {
            return null;
        }
    }
}
