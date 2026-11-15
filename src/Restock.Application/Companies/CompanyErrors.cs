using Restock.Application.Common;
using Restock.Domain.Enums;

namespace Restock.Application.Companies;

/// <summary>Errors of company profiles and moderation.</summary>
public static class CompanyErrors
{
    public static readonly Error NotFound = CommonErrors.NotFound("company");

    public static Error InvalidStatusChange(CompanyStatus from, string action) =>
        new("company.invalid_status_change", $"A company that is {from.ToString().ToLowerInvariant()} cannot be {action}.", ErrorType.Conflict);

    public static readonly Error PlatformCompany =
        new("company.platform_company", "The platform company cannot be moderated.", ErrorType.Forbidden);

    public static readonly Error NotActive =
        new("company.not_active", "Your company has not been approved yet, or is suspended.", ErrorType.Forbidden);
}

/// <summary>Errors of staff management and invitations.</summary>
public static class StaffErrors
{
    public static readonly Error NotFound = CommonErrors.NotFound("user");

    public static readonly Error EmailTaken =
        new("staff.email_taken", "An account with this email already exists.", ErrorType.Conflict);

    public static Error RoleNotAssignable(string role) =>
        new("staff.role_not_assignable", $"The role '{role}' cannot be given to users of this company.", ErrorType.Validation);

    public static readonly Error CannotChangeSelf =
        new("staff.cannot_change_self", "You cannot deactivate, delete or demote your own account.", ErrorType.Conflict);

    public static readonly Error LastAdmin =
        new("staff.last_admin", "The company must keep at least one active administrator.", ErrorType.Conflict);

    public static readonly Error InvitationInvalid =
        new("staff.invitation_invalid", "This invitation link is invalid, already used, or expired.", ErrorType.Validation);
}

/// <summary>Errors of company addresses.</summary>
public static class AddressErrors
{
    public static readonly Error NotFound = CommonErrors.NotFound("address");
}
