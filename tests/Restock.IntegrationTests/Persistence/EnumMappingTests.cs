using Npgsql;
using Npgsql.NameTranslation;
using Restock.Domain.Enums;

namespace Restock.IntegrationTests.Persistence;

/// <summary>
/// Guards the contract between the C# enums and the PostgreSQL enum types. If someone adds a
/// value to one side only, or reorders them, this fails here instead of at runtime with
/// "invalid input value for enum".
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class EnumMappingTests(TestDatabase database)
{
    public static TheoryData<Type, string> Enums => new()
    {
        { typeof(CompanyType), "company_type" },
        { typeof(CompanyStatus), "company_status" },
        { typeof(PartnershipStatus), "partnership_status" },
        { typeof(RevokeReason), "revoke_reason" },
        { typeof(AccountTokenPurpose), "account_token_purpose" },
        { typeof(UnitOfMeasure), "unit_of_measure" },
        { typeof(CartStatus), "cart_status" },
        { typeof(OrderStatus), "order_status" },
        { typeof(PaymentStatus), "payment_status" },
        { typeof(PaymentMethod), "payment_method" },
        { typeof(WaybillStatus), "waybill_status" },
        { typeof(IntegrationProvider), "integration_provider" },
        { typeof(SyncEntity), "sync_entity" },
        { typeof(SyncStatus), "sync_status" },
        { typeof(Language), "ui_language" },
    };

    [Theory]
    [MemberData(nameof(Enums))]
    public async Task Csharp_enum_matches_postgres_enum_labels_and_order(Type clrEnum, string pgType)
    {
        var translator = new NpgsqlSnakeCaseNameTranslator();   // the translator MapEnum uses
        var expected = Enum.GetNames(clrEnum).Select(translator.TranslateMemberName).ToList();

        var actual = new List<string>();
        await using var conn = new NpgsqlConnection(database.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(
            "SELECT e.enumlabel FROM pg_enum e JOIN pg_type t ON t.oid = e.enumtypid " +
            "WHERE t.typname = @t ORDER BY e.enumsortorder", conn);
        cmd.Parameters.AddWithValue("t", pgType);
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync()) actual.Add(reader.GetString(0));

        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Every_enum_in_the_domain_is_covered_by_this_test()
    {
        var covered = Enums.Select(row => (Type)row[0]).ToHashSet();
        var all = typeof(OrderStatus).Assembly.GetTypes()
            .Where(t => t.IsEnum && t.Namespace == typeof(OrderStatus).Namespace);
        Assert.All(all, t => Assert.Contains(t, covered));
    }
}
