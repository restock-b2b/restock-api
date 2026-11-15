using Restock.Application.Abstractions;

namespace Restock.Infrastructure.Security;

/// <summary>BCrypt password hashing with a work factor of 12 (roughly 250 ms per hash on current hardware).</summary>
internal sealed class BCryptPasswordHasher : IPasswordHasher
{
    private const int WorkFactor = 12;

    // Hash of a random value, computed once; only ever used to burn time.
    private static readonly string DummyHash =
        BCrypt.Net.BCrypt.HashPassword(Guid.NewGuid().ToString("N"), WorkFactor);

    public string Hash(string password) => BCrypt.Net.BCrypt.HashPassword(password, WorkFactor);

    public bool Verify(string password, string hash)
    {
        try { return BCrypt.Net.BCrypt.Verify(password, hash); }
        catch (Exception ex) when (ex is BCrypt.Net.SaltParseException or ArgumentException)
        {
            // Not a BCrypt hash, e.g. the placeholder of a user who has not accepted their invitation
            // (SaltParseException) or an empty value (ArgumentException).
            // Spend the same time as a real comparison so response timing does not reveal such accounts.
            SimulateVerify(password);
            return false;
        }
    }

    public void SimulateVerify(string password) => BCrypt.Net.BCrypt.Verify(password, DummyHash);
}
