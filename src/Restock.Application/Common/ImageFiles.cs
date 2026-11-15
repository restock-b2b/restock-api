namespace Restock.Application.Common;

/// <summary>An accepted image format.</summary>
/// <param name="Extension">The file extension used for stored files, without the dot.</param>
/// <param name="ContentType">The MIME type the file is served with.</param>
public sealed record ImageKind(string Extension, string ContentType);

/// <summary>
/// Upload rules for images. The type is decided from the file's first bytes ("magic numbers"),
/// never from its name or the Content-Type the browser sent - both are trivially faked.
/// SVG is refused on purpose: it can carry JavaScript that would run from the storage domain.
/// </summary>
public static class ImageFiles
{
    public const long MaxBytes = 5 * 1024 * 1024;

    public static ImageKind? Detect(ReadOnlySpan<byte> header)
    {
        if (header.Length >= 3 && header[0] == 0xFF && header[1] == 0xD8 && header[2] == 0xFF)
            return new ImageKind("jpg", "image/jpeg");
        if (header.Length >= 8 && header[..8].SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }))
            return new ImageKind("png", "image/png");
        if (header.Length >= 12 && header[..4].SequenceEqual("RIFF"u8) && header[8..12].SequenceEqual("WEBP"u8))
            return new ImageKind("webp", "image/webp");
        return null;
    }

    /// <summary>Reads the upload into memory, stopping as soon as it exceeds the limit.</summary>
    public static async Task<(MemoryStream? Data, Error? Error)> ReadAsync(Stream content, CancellationToken ct)
    {
        var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await content.ReadAsync(chunk, ct)) > 0)
        {
            if (buffer.Length + read > MaxBytes) return (null, FileErrors.TooLarge);
            buffer.Write(chunk, 0, read);
        }
        if (buffer.Length == 0) return (null, FileErrors.Empty);
        buffer.Position = 0;
        return (buffer, null);
    }
}

/// <summary>Errors of file uploads.</summary>
public static class FileErrors
{
    public static readonly Error TooLarge =
        new("file.too_large", $"Images can be at most {ImageFiles.MaxBytes / 1024 / 1024} MB.", ErrorType.Validation);
    public static readonly Error Empty =
        new("file.empty", "The file is empty.", ErrorType.Validation);
    public static readonly Error UnsupportedImage =
        new("file.unsupported_image", "Upload a JPEG, PNG or WebP image.", ErrorType.Validation);
    public static readonly Error StorageNotConfigured =
        new("file.storage_not_configured", "File storage is not configured on this server.", ErrorType.ExternalService);
}
