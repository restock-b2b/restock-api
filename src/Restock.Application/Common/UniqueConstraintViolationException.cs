namespace Restock.Application.Common;

/// <summary>
/// A database unique constraint rejected a write. Thrown by Infrastructure in place of the
/// provider-specific exception (Npgsql's PostgresException), so Application code can react
/// to "duplicate tax id" without knowing which database it runs on.
/// </summary>
public sealed class UniqueConstraintViolationException(string? constraintName, Exception innerException)
    : Exception($"Unique constraint '{constraintName}' was violated.", innerException)
{
    public string? ConstraintName { get; } = constraintName;
}
