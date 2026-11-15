using FluentValidation;
using FluentValidation.Results;

namespace Restock.Application.Common;

/// <summary>FluentValidation helpers and the validation rules shared across features.</summary>
public static class ValidationExtensions
{
    public static ValidationError ToError(this ValidationResult result) =>
        new(result.Errors
            .GroupBy(e => e.PropertyName)
            .ToDictionary(g => g.Key, g => g.Select(e => e.ErrorMessage).Distinct().ToArray()));

    /// <summary><c>if (await validator.CheckAsync(cmd, ct) is { } error) return error;</c></summary>
    public static async Task<ValidationError?> CheckAsync<T>(this IValidator<T> validator, T instance, CancellationToken ct)
    {
        var result = await validator.ValidateAsync(instance, ct);
        return result.IsValid ? null : result.ToError();
    }
}

/// <summary>Reusable rules for values that recur across features.</summary>
public static class Rules
{
    /// <summary>Georgian IBAN: GE + 2 check digits + 2-letter bank code + 16 digits.</summary>
    public static IRuleBuilderOptions<T, string?> GeorgianIban<T>(this IRuleBuilder<T, string?> rule) =>
        rule.Matches("^GE[0-9]{2}[A-Z]{2}[0-9]{16}$").WithMessage("IBAN must look like GE29NB0000000101904917.");

    public static IRuleBuilderOptions<T, string?> HttpUrl<T>(this IRuleBuilder<T, string?> rule) =>
        rule.Must(u => u is null || (Uri.TryCreate(u, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https"))
            .WithMessage("Must be an http(s) URL.");

    public static IRuleBuilderOptions<T, string?> Barcode<T>(this IRuleBuilder<T, string?> rule) =>
        rule.Matches("^[0-9]{8,14}$").WithMessage("Barcode must be 8 to 14 digits (EAN-8, EAN-13, GTIN-14).");

    /// <summary>One password policy everywhere: registration, invitation, reset, change.</summary>
    public static IRuleBuilderOptions<T, string> Password<T>(this IRuleBuilder<T, string> rule) =>
        rule.NotEmpty().Length(8, 128).WithMessage("Password must be 8 to 128 characters.");

    public static IRuleBuilderOptions<T, decimal> Money<T>(this IRuleBuilder<T, decimal> rule) =>
        rule.GreaterThanOrEqualTo(0).PrecisionScale(14, 4, ignoreTrailingZeros: true);

    public static IRuleBuilderOptions<T, decimal> Quantity<T>(this IRuleBuilder<T, decimal> rule) =>
        rule.GreaterThan(0).PrecisionScale(12, 3, ignoreTrailingZeros: true);
}

/// <summary>Application-wide settings (configuration section <c>App</c>).</summary>
public sealed class AppOptions
{
    public const string SectionName = "App";

    /// <summary>Where the React app runs; used to build links in emails.</summary>
    public string FrontendBaseUrl { get; init; } = "http://localhost:5173";
}
