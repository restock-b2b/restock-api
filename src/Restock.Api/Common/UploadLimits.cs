namespace Restock.Api.Common;

/// <summary>Request size limits of upload endpoints.</summary>
public static class UploadLimits
{
    /// <summary>
    /// Whole multipart request: the 5 MB image (enforced exactly by ImageFiles) plus form overhead.
    /// Kestrel rejects anything larger with 413 before the body is read.
    /// </summary>
    public const long RequestBytes = 6 * 1024 * 1024;
}
