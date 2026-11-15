using Restock.Application.Auth;
using Restock.Domain.Enums;

namespace Restock.UnitTests.Auth;

public sealed class RegisterCommandValidatorTests
{
    private readonly RegisterCommandValidator _validator = new();

    private static readonly RegisterCommand Valid = new(
        "Nikora Market LLC", "Nikora", "404555111", CompanyType.Retailer, null,
        "Nika", "Torua", "nika@nikora.ge", "Correct-Horse-9");

    [Fact]
    public void A_complete_registration_is_valid() =>
        Assert.True(_validator.Validate(Valid).IsValid);

    [Theory]
    [InlineData("12345678")]       // 8 digits
    [InlineData("123456789012")]   // 12 digits
    [InlineData("40455511A")]      // not a number
    public void Tax_id_must_be_9_to_11_digits(string taxId) =>
        AssertInvalid(Valid with { TaxId = taxId }, nameof(RegisterCommand.TaxId));

    [Fact]
    public void A_missing_company_type_is_rejected_rather_than_defaulted() =>
        // A non-nullable enum would silently become 'Distributor' when the field is omitted.
        AssertInvalid(Valid with { CompanyType = null }, nameof(RegisterCommand.CompanyType));

    [Theory]
    [InlineData("short")]
    [InlineData("")]
    public void Password_must_be_at_least_8_characters(string password) =>
        AssertInvalid(Valid with { Password = password }, nameof(RegisterCommand.Password));

    [Fact]
    public void Email_must_be_an_email() =>
        AssertInvalid(Valid with { Email = "not-an-email" }, nameof(RegisterCommand.Email));

    private void AssertInvalid(RegisterCommand command, string property)
    {
        var result = _validator.Validate(command);
        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.PropertyName == property);
    }
}
