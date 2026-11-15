namespace Restock.Application.Common;

/// <summary>Errors shared by every feature.</summary>
public static class CommonErrors
{
    /// <summary>
    /// Also used when the row exists but belongs to another company: answering 403 would confirm
    /// to the caller that it exists.
    /// </summary>
    public static Error NotFound(string entity) =>
        new($"{entity}.not_found", $"{char.ToUpperInvariant(entity[0])}{entity[1..].Replace('_', ' ')} not found.", ErrorType.NotFound);

    public static readonly Error Forbidden =
        new("forbidden", "You do not have permission to do this.", ErrorType.Forbidden);

    public static readonly Error ConcurrentUpdate =
        new("concurrent_update", "Someone else changed this at the same time. Reload and try again.", ErrorType.Conflict);
}

/// <summary>An optimistic-concurrency check failed (the row changed since it was read).</summary>
public sealed class ConcurrencyConflictException(Exception innerException)
    : Exception("The row was modified by another transaction.", innerException);
