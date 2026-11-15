namespace Restock.Application.Abstractions;

/// <summary>
/// Object storage for uploaded files (product images, company logos). RustFS in development and
/// compose; any S3-compatible service in production.
/// </summary>
public interface IFileStorage
{
    /// <summary>False when no storage is configured: uploads are refused with a clear error.</summary>
    bool IsConfigured { get; }

    /// <summary>Stores the object and returns the public URL browsers load it from.</summary>
    Task<string> UploadAsync(string key, Stream content, string contentType, CancellationToken ct = default);

    Task DeleteAsync(string key, CancellationToken ct = default);

    /// <summary>The object key if the URL points into this storage; <see langword="null"/> for external URLs.</summary>
    string? KeyFromUrl(string url);
}
