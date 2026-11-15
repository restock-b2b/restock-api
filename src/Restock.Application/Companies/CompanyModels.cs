using FluentValidation;
using Restock.Application.Common;
using Restock.Domain.Enums;

namespace Restock.Application.Companies;

// ------------------------------------------------------------- company profile

/// <summary>A company's full profile, as its own users and platform administrators see it.</summary>
/// <param name="Id">The company ID.</param>
/// <param name="LegalName">The registered legal name.</param>
/// <param name="BrandName">The trading name shown to other companies, if different from the legal name.</param>
/// <param name="TaxId">The Georgian tax identification number. Fixed at registration.</param>
/// <param name="Type">Whether the company sells, buys, or both. Fixed at registration.</param>
/// <param name="Status">The moderation status; only active companies can trade.</param>
/// <param name="Email">The company's contact email, if any.</param>
/// <param name="Phone">The company's contact phone, if any.</param>
/// <param name="LegalAddress">The registered address, if any.</param>
/// <param name="BankAccount">The Georgian IBAN, if any.</param>
/// <param name="LogoUrl">The logo, if any.</param>
/// <param name="VatPayer">Whether the company is registered for VAT. A distributor that is not charges no VAT.</param>
/// <param name="ApprovedAt">When a platform administrator first approved the company.</param>
/// <param name="CreatedAt">When the company registered.</param>
public sealed record CompanyProfile(
    Guid Id, string LegalName, string? BrandName, string TaxId, CompanyType Type, CompanyStatus Status,
    string? Email, string? Phone, string? LegalAddress, string? BankAccount, string? LogoUrl,
    bool VatPayer, DateTimeOffset? ApprovedAt, DateTimeOffset CreatedAt);

/// <summary>Updates the caller's company profile.</summary>
/// <remarks>
/// The tax ID and company type are part of the company's identity and are deliberately absent:
/// changing them requires a platform administrator, not a form.
/// </remarks>
/// <param name="LegalName">The registered legal name, up to 255 characters.</param>
/// <param name="BrandName">An optional trading name, up to 255 characters.</param>
/// <param name="Email">An optional contact email.</param>
/// <param name="Phone">An optional contact phone, up to 32 characters.</param>
/// <param name="LegalAddress">The optional registered address.</param>
/// <param name="BankAccount">An optional Georgian IBAN, for example <c>GE29NB0000000101904917</c>.</param>
/// <param name="LogoUrl">An optional absolute HTTP(S) URL of the logo. To upload a file, use <c>PUT /companies/me/logo</c>.</param>
/// <param name="VatPayer">Whether the company is registered for VAT.</param>
public sealed record UpdateCompanyCommand(
    string LegalName, string? BrandName, string? Email, string? Phone, string? LegalAddress,
    string? BankAccount, string? LogoUrl, bool VatPayer);

/// <summary>The public card of a company, visible to every signed-in user.</summary>
/// <param name="Id">The company ID.</param>
/// <param name="Name">The display name (the brand name, or else the legal name).</param>
/// <param name="Type">Whether the company sells, buys, or both.</param>
/// <param name="LogoUrl">The logo, if any.</param>
public sealed record PublicCompany(Guid Id, string Name, CompanyType Type, string? LogoUrl);

/// <summary>A distributor the caller could partner with.</summary>
/// <param name="Id">The distributor's company ID.</param>
/// <param name="Name">The display name.</param>
/// <param name="LogoUrl">The logo, if any.</param>
/// <param name="ProductCount">The number of active products the distributor offers.</param>
/// <param name="PartnershipStatus">The status of the caller's partnership with the distributor, or <see langword="null"/> if none exists.</param>
public sealed record DistributorCard(Guid Id, string Name, string? LogoUrl, int ProductCount, PartnershipStatus? PartnershipStatus);

/// <summary>Validates <see cref="UpdateCompanyCommand"/>.</summary>
public sealed class UpdateCompanyValidator : AbstractValidator<UpdateCompanyCommand>
{
    public UpdateCompanyValidator()
    {
        RuleFor(x => x.LegalName).NotEmpty().MaximumLength(255);
        RuleFor(x => x.BrandName).MaximumLength(255);
        RuleFor(x => x.Email).EmailAddress().MaximumLength(254).When(x => x.Email is not null);
        RuleFor(x => x.Phone).MaximumLength(32);
        RuleFor(x => x.BankAccount).GeorgianIban().When(x => !string.IsNullOrEmpty(x.BankAccount));
        RuleFor(x => x.LogoUrl).HttpUrl();
    }
}

// ------------------------------------------------------------- admin

/// <summary>A company in the platform administrators' moderation list.</summary>
/// <param name="Id">The company ID.</param>
/// <param name="LegalName">The registered legal name.</param>
/// <param name="BrandName">The trading name, if any.</param>
/// <param name="TaxId">The Georgian tax identification number.</param>
/// <param name="Type">Whether the company sells, buys, or both.</param>
/// <param name="Status">The moderation status.</param>
/// <param name="Email">The contact email, if any.</param>
/// <param name="Phone">The contact phone, if any.</param>
/// <param name="UserCount">The number of users of the company, excluding deleted ones.</param>
/// <param name="CreatedAt">When the company registered.</param>
/// <param name="ApprovedAt">When the company was first approved, if ever.</param>
public sealed record CompanyAdminRow(
    Guid Id, string LegalName, string? BrandName, string TaxId, CompanyType Type, CompanyStatus Status,
    string? Email, string? Phone, int UserCount, DateTimeOffset CreatedAt, DateTimeOffset? ApprovedAt);

/// <summary>Filters for the moderation list.</summary>
/// <param name="Status">Only companies in this status.</param>
/// <param name="Type">Only companies of this type.</param>
/// <param name="Q">Case-insensitive filter on the legal name, brand name or tax ID.</param>
public sealed record CompanyAdminFilter(CompanyStatus? Status, CompanyType? Type, string? Q);

/// <summary>A request body that carries an optional, human-readable reason.</summary>
/// <param name="Reason">Shown to the affected party and recorded in the audit log.</param>
public sealed record ReasonCommand(string? Reason);

// ------------------------------------------------------------- staff

/// <summary>A user of the caller's company.</summary>
/// <param name="Id">The user ID.</param>
/// <param name="Email">The sign-in email address.</param>
/// <param name="FirstName">The first name.</param>
/// <param name="LastName">The last name.</param>
/// <param name="Phone">The phone number, if any.</param>
/// <param name="Roles">The codes of the user's roles, for example <c>distributor_admin</c>.</param>
/// <param name="Status"><c>active</c>, <c>disabled</c>, or <c>invited</c> (the invitation has not been accepted).</param>
/// <param name="LastLoginAt">When the user last signed in, if ever.</param>
/// <param name="CreatedAt">When the user was created or invited.</param>
public sealed record StaffMember(
    Guid Id, string Email, string FirstName, string LastName, string? Phone,
    IReadOnlyList<string> Roles, string Status, DateTimeOffset? LastLoginAt, DateTimeOffset CreatedAt);

/// <summary>Invites a colleague to the caller's company.</summary>
/// <param name="Email">The invitee's email address; it must not already be registered.</param>
/// <param name="FirstName">The first name, up to 100 characters.</param>
/// <param name="LastName">The last name, up to 100 characters.</param>
/// <param name="Phone">An optional phone number, up to 32 characters.</param>
/// <param name="Roles">At least one role code from <c>GET /roles</c>.</param>
public sealed record InviteStaffCommand(string Email, string FirstName, string LastName, string? Phone, IReadOnlyList<string> Roles);

/// <summary>Updates a staff member.</summary>
/// <param name="FirstName">The first name, up to 100 characters.</param>
/// <param name="LastName">The last name, up to 100 characters.</param>
/// <param name="Phone">An optional phone number, up to 32 characters.</param>
/// <param name="IsActive">Whether the user may sign in. Deactivating ends all of the user's sessions.</param>
public sealed record UpdateStaffCommand(string FirstName, string LastName, string? Phone, bool IsActive);

/// <summary>Replaces a staff member's roles.</summary>
/// <param name="Roles">At least one role code from <c>GET /roles</c>. Roles not listed are removed.</param>
public sealed record SetRolesCommand(IReadOnlyList<string> Roles);

/// <summary>A role that can be granted to users.</summary>
/// <param name="Code">The stable role code, for example <c>retailer_buyer</c>.</param>
/// <param name="Name">The display name.</param>
/// <param name="Description">What the role allows, if described.</param>
public sealed record RoleInfo(string Code, string Name, string? Description);

/// <summary>Validates <see cref="InviteStaffCommand"/>.</summary>
public sealed class InviteStaffValidator : AbstractValidator<InviteStaffCommand>
{
    public InviteStaffValidator()
    {
        RuleFor(x => x.Email).NotEmpty().EmailAddress().MaximumLength(254);
        RuleFor(x => x.FirstName).NotEmpty().MaximumLength(100);
        RuleFor(x => x.LastName).NotEmpty().MaximumLength(100);
        RuleFor(x => x.Phone).MaximumLength(32);
        RuleFor(x => x.Roles).NotEmpty().WithMessage("Give the new colleague at least one role.");
    }
}

/// <summary>Validates <see cref="UpdateStaffCommand"/>.</summary>
public sealed class UpdateStaffValidator : AbstractValidator<UpdateStaffCommand>
{
    public UpdateStaffValidator()
    {
        RuleFor(x => x.FirstName).NotEmpty().MaximumLength(100);
        RuleFor(x => x.LastName).NotEmpty().MaximumLength(100);
        RuleFor(x => x.Phone).MaximumLength(32);
    }
}

// ------------------------------------------------------------- addresses

/// <summary>A delivery or legal address of a company.</summary>
/// <param name="Id">The address ID.</param>
/// <param name="Label">A short name for the address, for example "Main store".</param>
/// <param name="Line1">The street and number.</param>
/// <param name="Line2">Additional address details, if any.</param>
/// <param name="City">The city.</param>
/// <param name="Region">The region, if any.</param>
/// <param name="PostalCode">The postal code, if any.</param>
/// <param name="Latitude">The latitude in decimal degrees, if known.</param>
/// <param name="Longitude">The longitude in decimal degrees, if known.</param>
/// <param name="ContactName">Who receives deliveries, if specified.</param>
/// <param name="ContactPhone">The receiving contact's phone, if specified.</param>
/// <param name="IsDefault">Whether this is the company's default delivery address. Exactly one address is the default.</param>
public sealed record AddressDto(
    Guid Id, string Label, string Line1, string? Line2, string City, string? Region, string? PostalCode,
    decimal? Latitude, decimal? Longitude, string? ContactName, string? ContactPhone, bool IsDefault);

/// <summary>Creates or updates an address.</summary>
/// <param name="Label">A short name for the address, up to 100 characters.</param>
/// <param name="Line1">The street and number, up to 500 characters.</param>
/// <param name="Line2">Optional additional details.</param>
/// <param name="City">The city, up to 100 characters.</param>
/// <param name="Region">An optional region, up to 100 characters.</param>
/// <param name="PostalCode">An optional postal code, up to 20 characters.</param>
/// <param name="Latitude">An optional latitude, from -90 to 90.</param>
/// <param name="Longitude">An optional longitude, from -180 to 180.</param>
/// <param name="ContactName">Who receives deliveries, up to 150 characters.</param>
/// <param name="ContactPhone">The receiving contact's phone, up to 32 characters.</param>
/// <param name="IsDefault">Make this the default delivery address.</param>
public sealed record AddressCommand(
    string Label, string Line1, string? Line2, string City, string? Region, string? PostalCode,
    decimal? Latitude, decimal? Longitude, string? ContactName, string? ContactPhone, bool IsDefault);

/// <summary>Validates <see cref="AddressCommand"/>.</summary>
public sealed class AddressValidator : AbstractValidator<AddressCommand>
{
    public AddressValidator()
    {
        RuleFor(x => x.Label).NotEmpty().MaximumLength(100);
        RuleFor(x => x.Line1).NotEmpty().MaximumLength(500);
        RuleFor(x => x.City).NotEmpty().MaximumLength(100);
        RuleFor(x => x.Region).MaximumLength(100);
        RuleFor(x => x.PostalCode).MaximumLength(20);
        RuleFor(x => x.Latitude).InclusiveBetween(-90, 90);
        RuleFor(x => x.Longitude).InclusiveBetween(-180, 180);
        RuleFor(x => x.ContactName).MaximumLength(150);
        RuleFor(x => x.ContactPhone).MaximumLength(32);
    }
}
