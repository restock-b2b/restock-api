namespace Restock.Application.Auth;

/// <summary>Custom claim names carried in the access token. Standard ones (sub, email, jti) come from JwtRegisteredClaimNames.</summary>
public static class RestockClaims
{
    public const string CompanyId = "company_id";
    public const string CompanyType = "company_type";
    public const string CompanyStatus = "company_status";
    public const string SecurityStamp = "sstamp";
    public const string Role = "role";
    public const string Permission = "perm";
}
