using FluentValidation;
using Restock.Application.Common;

namespace Restock.Application.Auth;

/// <summary>Validates <see cref="RegisterCommand"/>.</summary>
public sealed class RegisterCommandValidator : AbstractValidator<RegisterCommand>
{
    public RegisterCommandValidator()
    {
        RuleFor(x => x.LegalName).NotEmpty().MaximumLength(255);
        RuleFor(x => x.BrandName).MaximumLength(255);
        RuleFor(x => x.TaxId).NotEmpty()
            .Matches("^[0-9]{9,11}$").WithMessage("Tax ID must be 9 to 11 digits.");   // same rule as the DB CHECK
        RuleFor(x => x.CompanyType).NotNull().IsInEnum()
            // 'platform' is the marketplace operator; it is created by the bootstrapper, never registered.
            .Must(t => t != Domain.Enums.CompanyType.Platform).WithMessage("Company type must be distributor, retailer or both.");
        RuleFor(x => x.CompanyPhone).MaximumLength(32);
        RuleFor(x => x.FirstName).NotEmpty().MaximumLength(100);
        RuleFor(x => x.LastName).NotEmpty().MaximumLength(100);
        RuleFor(x => x.Email).NotEmpty().EmailAddress().MaximumLength(254);
        RuleFor(x => x.Password).Password();
    }
}

/// <summary>Validates <see cref="UpdateProfileCommand"/>, with the same limits as a staff member's details.</summary>
public sealed class UpdateProfileCommandValidator : AbstractValidator<UpdateProfileCommand>
{
    public UpdateProfileCommandValidator()
    {
        RuleFor(x => x.FirstName).NotEmpty().MaximumLength(100);
        RuleFor(x => x.LastName).NotEmpty().MaximumLength(100);
        RuleFor(x => x.Phone).MaximumLength(32);
    }
}

/// <summary>Validates <see cref="LoginCommand"/>.</summary>
public sealed class LoginCommandValidator : AbstractValidator<LoginCommand>
{
    public LoginCommandValidator()
    {
        RuleFor(x => x.Email).NotEmpty().MaximumLength(254);
        RuleFor(x => x.Password).NotEmpty().MaximumLength(128);   // caps BCrypt work on absurd inputs
    }
}
