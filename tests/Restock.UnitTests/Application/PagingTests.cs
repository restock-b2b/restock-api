using Restock.Application.Common;

namespace Restock.UnitTests.Application;

public sealed class PagingTests
{
    [Fact]
    public void Defaults_to_the_first_page_of_fifty()
    {
        var page = new PageRequest();

        Assert.Equal(1, page.Page);
        Assert.Equal(50, page.PageSize);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(-5, 1)]
    [InlineData(3, 3)]
    public void Clamps_the_page_number_to_at_least_one(int requested, int expected) =>
        Assert.Equal(expected, new PageRequest { Page = requested }.Page);

    [Theory]
    [InlineData(0, 1)]
    [InlineData(-1, 1)]
    [InlineData(25, 25)]
    [InlineData(10_000, PageRequest.MaxPageSize)]
    public void Clamps_the_page_size_between_one_and_the_maximum(int requested, int expected) =>
        Assert.Equal(expected, new PageRequest { PageSize = requested }.PageSize);

    [Fact]
    public void Exposes_only_page_and_page_size_so_the_api_contract_has_no_extra_parameters()
    {
        // Model binding and the OpenAPI generator see every public instance property. Computed
        // helpers here would appear to API consumers as query parameters they must never send.
        var properties = typeof(PageRequest).GetProperties().Select(p => p.Name).Order();

        Assert.Equal(["Page", "PageSize"], properties);
    }

    [Theory]
    [InlineData(0, 10, 0)]
    [InlineData(1, 10, 1)]
    [InlineData(10, 10, 1)]
    [InlineData(11, 10, 2)]
    public void Counts_pages_rounding_up(int total, int pageSize, int expected) =>
        Assert.Equal(expected, new PagedResult<int>([], 1, pageSize, total).TotalPages);
}
