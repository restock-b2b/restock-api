using System.ComponentModel.DataAnnotations;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Channels;
using Microsoft.Extensions.Options;
using Restock.Application.Abstractions;
using Restock.Domain.Enums;

namespace Restock.Infrastructure.Integrations;

/// <summary>Settings of external integrations (configuration section <c>Integrations</c>).</summary>
public sealed class IntegrationsOptions : IValidatableObject
{
    public const string SectionName = "Integrations";

    /// <summary>Base64 of 32 random bytes. User-secrets or environment variables only - never appsettings.</summary>
    [Required] public string EncryptionKey { get; init; } = "";

    /// <summary>Use the built-in ERP simulator for every ERP provider (development and demos).</summary>
    public bool UseSimulators { get; init; }

    public IEnumerable<ValidationResult> Validate(ValidationContext context)
    {
        var bytes = new Span<byte>(new byte[64]);
        if (!Convert.TryFromBase64String(EncryptionKey, bytes, out var length) || length != 32)
            yield return new ValidationResult("Integrations:EncryptionKey must be base64 of exactly 32 bytes.", [nameof(EncryptionKey)]);
    }
}

/// <summary>
/// AES-256-GCM: confidential and tamper-evident. Layout: version(1) | nonce(12) | tag(16) | ciphertext.
/// The version byte leaves room to rotate the key or algorithm without guessing what old rows hold.
/// </summary>
internal sealed class AesGcmCredentialProtector(IOptions<IntegrationsOptions> options) : ICredentialProtector
{
    private const byte Version = 1;
    private const int NonceSize = 12, TagSize = 16;
    private readonly byte[] _key = Convert.FromBase64String(options.Value.EncryptionKey);

    public byte[] Protect(string plaintext)
    {
        var plain = Encoding.UTF8.GetBytes(plaintext);
        var output = new byte[1 + NonceSize + TagSize + plain.Length];
        output[0] = Version;
        var nonce = output.AsSpan(1, NonceSize);
        RandomNumberGenerator.Fill(nonce);   // never reuse a nonce with the same key
        using var aes = new AesGcm(_key, TagSize);
        aes.Encrypt(nonce, plain, output.AsSpan(1 + NonceSize + TagSize), output.AsSpan(1 + NonceSize, TagSize));
        return output;
    }

    public string Unprotect(byte[] protectedData)
    {
        if (protectedData.Length < 1 + NonceSize + TagSize || protectedData[0] != Version)
            throw new CryptographicException("Unknown credential format.");
        var plain = new byte[protectedData.Length - 1 - NonceSize - TagSize];
        using var aes = new AesGcm(_key, TagSize);
        aes.Decrypt(protectedData.AsSpan(1, NonceSize), protectedData.AsSpan(1 + NonceSize + TagSize),
            protectedData.AsSpan(1 + NonceSize, TagSize), plain);   // throws if the data was altered
        return Encoding.UTF8.GetString(plain);
    }
}

/// <summary>In-process queue between the request that starts a sync and the background worker.</summary>
internal sealed class ChannelSyncQueue : ISyncQueue
{
    private readonly Channel<Guid> _channel = Channel.CreateUnbounded<Guid>(new UnboundedChannelOptions { SingleReader = true });

    public ValueTask EnqueueAsync(Guid runId, CancellationToken ct = default) => _channel.Writer.WriteAsync(runId, ct);

    public IAsyncEnumerable<Guid> ReadAllAsync(CancellationToken ct) => _channel.Reader.ReadAllAsync(ct);
}

/// <summary>
/// Stands in for FINA, Optimo and other ERPs until their real connectors are written (stage 5),
/// so the whole sync pipeline can be built, tested and demonstrated now. Credentials need a
/// username and password. Password "wrong" fails the connection test; "fail-sync" drops the
/// connection halfway through a stock sync.
/// </summary>
internal sealed class SimulatedErpConnector : IErpConnector
{
    private static readonly (string Id, string Sku, string Name, string NameEn, string Barcode, string Unit, decimal Price)[] Catalog =
    [
        ("SIM-001", "BRJ-05", "ბორჯომი 0.5ლ", "Borjomi 0.5L", "4860000000017", "pcs", 1.85m),
        ("SIM-002", "NAB-10", "ნაბეღლავი 1ლ", "Nabeghlavi 1L", "4860000000024", "pcs", 1.60m),
        ("SIM-003", "SRM-05", "საირმე 0.5ლ", "Sairme 0.5L", "4860000000031", "pcs", 1.45m),
        ("SIM-004", "ZDZ-05", "ლიმონათი ზედაზენი 0.5ლ", "Zedazeni lemonade 0.5L", "4860000000048", "pcs", 1.30m),
        ("SIM-005", "MLK-10", "რძე 3.2% 1ლ", "Milk 3.2% 1L", "4860000000055", "pcs", 3.40m),
        ("SIM-006", "SLG-KG", "სულგუნი", "Sulguni cheese", "4860000000062", "kg", 16.50m),
        ("SIM-007", "SHT-01", "შოთის პური", "Shoti bread", "4860000000079", "pcs", 0.90m),
        ("SIM-008", "CHR-01", "ჩურჩხელა", "Churchkhela", "4860000000086", "pcs", 2.20m),
        ("SIM-009", "TKM-05", "ტყემალი 0.5ლ", "Tkemali sauce 0.5L", "4860000000093", "pcs", 4.10m),
        ("SIM-010", "OIL-10", "მზესუმზირის ზეთი 1ლ", "Sunflower oil 1L", "4860000000109", "l", 5.75m),
    ];

    private static readonly (string Id, string Name, int Multiplier)[] Depots =
    [
        ("SIM-WH-TBS", "Tbilisi depot", 40),
        ("SIM-WH-BTM", "Batumi depot", 15),
    ];

    public bool Supports(IntegrationProvider provider) => provider is not IntegrationProvider.RsGe;

    public Task<ConnectionTestResult> TestAsync(ErpConnection connection, CancellationToken ct) =>
        Task.FromResult(Authenticate(connection) is { } problem
            ? new ConnectionTestResult(false, problem)
            : new ConnectionTestResult(true, $"Connected to the {connection.Provider} simulator: {Catalog.Length} products, {Depots.Length} warehouses."));

    public async IAsyncEnumerable<ErpProduct> GetProductsAsync(ErpConnection connection, [EnumeratorCancellation] CancellationToken ct)
    {
        EnsureAuthenticated(connection);
        foreach (var p in Catalog)
        {
            await Task.Yield();   // behave like a paged remote API
            yield return new ErpProduct(p.Id, p.Sku, p.Name, p.NameEn, p.Barcode, p.Unit, 18m);
        }
    }

    public async IAsyncEnumerable<ErpStock> GetStockAsync(ErpConnection connection, [EnumeratorCancellation] CancellationToken ct)
    {
        EnsureAuthenticated(connection);
        var failHalfway = connection.Credentials.GetValueOrDefault("password") == "fail-sync";
        var i = 0;
        foreach (var depot in Depots)
        foreach (var p in Catalog)
        {
            if (failHalfway && ++i > Catalog.Length) throw new TimeoutException("The ERP stopped responding (simulated).");
            await Task.Yield();
            yield return new ErpStock(p.Id, depot.Id, depot.Name, (Array.IndexOf(Catalog, p) + 1) * depot.Multiplier);
        }
    }

    public async IAsyncEnumerable<ErpPrice> GetPricesAsync(ErpConnection connection, [EnumeratorCancellation] CancellationToken ct)
    {
        EnsureAuthenticated(connection);
        foreach (var p in Catalog)
        {
            await Task.Yield();
            yield return new ErpPrice(p.Id, p.Price);
        }
    }

    private static string? Authenticate(ErpConnection c) =>
        !c.Credentials.TryGetValue("username", out var u) || string.IsNullOrWhiteSpace(u) ||
        !c.Credentials.TryGetValue("password", out var p) || string.IsNullOrWhiteSpace(p)
            ? "Credentials need a username and a password."
            : p == "wrong" ? "The ERP rejected the username or password." : null;

    private static void EnsureAuthenticated(ErpConnection c)
    {
        if (Authenticate(c) is { } problem) throw new UnauthorizedAccessException(problem);
    }
}
