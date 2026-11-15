using System.Diagnostics.CodeAnalysis;

namespace Restock.Application.Common;

/// <summary>What kind of failure an <see cref="Error"/> is. The API maps each to an HTTP status.</summary>
public enum ErrorType
{
    Validation,
    Unauthorized,
    Forbidden,
    NotFound,
    Conflict,
    Locked,
    /// <summary>An outside system (RS.ge, an ERP) failed or refused; not Restock's fault.</summary>
    ExternalService,
}

/// <summary>
/// An expected failure - wrong password, duplicate email - as opposed to a bug, which stays an exception.
/// <see cref="Code"/> is stable, so clients may switch on it; <see cref="Message"/> is for people.
/// </summary>
public record Error(string Code, string Message, ErrorType Type);

/// <summary>Input validation failed. Errors are keyed by property name.</summary>
public sealed record ValidationError(IReadOnlyDictionary<string, string[]> Errors)
    : Error("validation_failed", "One or more validation errors occurred.", ErrorType.Validation);

/// <summary>Outcome of an operation that returns nothing on success.</summary>
public class Result
{
    protected Result(Error? error) => Error = error;

    public Error? Error { get; }

    [MemberNotNullWhen(false, nameof(Error))]
    public bool IsSuccess => Error is null;

    public static Result Success() => new(null);

    public static implicit operator Result(Error error) => new(error);
}

/// <summary>Outcome of an operation: either a value or an <see cref="Error"/>, never both.</summary>
public sealed class Result<T> : Result
{
    private readonly T? _value;

    private Result(T value) : base(null) => _value = value;
    private Result(Error error) : base(error) { }

    /// <summary>The value. Reading it from a failed result is a programming error and throws.</summary>
    public T Value => IsSuccess
        ? _value!
        : throw new InvalidOperationException($"Result failed with '{Error.Code}' and has no value.");

    public static implicit operator Result<T>(T value) => new(value);
    public static implicit operator Result<T>(Error error) => new(error);
}
