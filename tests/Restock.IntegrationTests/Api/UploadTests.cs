using System.Net;
using System.Net.Http.Headers;

namespace Restock.IntegrationTests.Api;

[Collection(DatabaseCollection.Name)]
public sealed class UploadTests : IDisposable
{
    private static readonly byte[] PngHeader = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    private readonly RestockApiFactory _factory;
    private readonly Marketplace _m;

    public UploadTests(TestDatabase database)
    {
        _factory = new RestockApiFactory(database);
        _m = new Marketplace(_factory);
    }

    public void Dispose() => _factory.Dispose();

    [Fact]
    public async Task A_product_image_is_stored_shown_and_removed_with_its_file()
    {
        var d = await _m.DistributorWithStockAsync();

        var image = await d.Company.Http.PostAsync($"/api/v1/products/{d.ProductId}/images/upload",
            Form(Png(2048), "borjomi.png", ("altText", "Borjomi bottle"), ("isPrimary", "true"))).Expect(HttpStatusCode.Created);

        var url = image.Str("url");
        Assert.StartsWith(InMemoryFileStorage.BaseUrl + $"products/{d.Company.CompanyId:N}/{d.ProductId:N}/", url);
        Assert.EndsWith(".png", url);                                   // our name, not "borjomi.png"
        var stored = _factory.Files.Objects[url[InMemoryFileStorage.BaseUrl.Length..]];
        Assert.Equal("image/png", stored.ContentType);

        var detail = await d.Company.Http.GetAsync($"/api/v1/products/{d.ProductId}").Expect(HttpStatusCode.OK);
        var shown = Assert.Single(detail.GetProperty("images").EnumerateArray());
        Assert.True(shown.GetProperty("isPrimary").GetBoolean());

        await d.Company.Http.DeleteAsync($"/api/v1/products/{d.ProductId}/images/{shown.Guid("id")}").Expect(HttpStatusCode.NoContent);
        Assert.False(_factory.Files.Objects.ContainsKey(url[InMemoryFileStorage.BaseUrl.Length..]));   // no orphaned file
    }

    [Fact]
    public async Task Files_are_judged_by_content_not_by_name()
    {
        var d = await _m.DistributorWithStockAsync();
        var url = $"/api/v1/products/{d.ProductId}/images/upload";

        var svg = "<svg xmlns='http://www.w3.org/2000/svg'><script>alert(document.cookie)</script></svg>"u8.ToArray();
        await d.Company.Http.PostAsync(url, Form(svg, "innocent.png")).ExpectProblem(HttpStatusCode.BadRequest, "file.unsupported_image");
        await d.Company.Http.PostAsync(url, Form(Png(5 * 1024 * 1024 + 1), "huge.png")).ExpectProblem(HttpStatusCode.BadRequest, "file.too_large");
        Assert.Empty(_factory.Files.Objects);   // nothing was stored for either
    }

    [Fact]
    public async Task Only_the_owner_can_add_images_to_a_product()
    {
        var d = await _m.DistributorWithStockAsync();
        var other = await _m.CompanyAsync("distributor");

        await other.Http.PostAsync($"/api/v1/products/{d.ProductId}/images/upload", Form(Png(100), "x.png"))
            .ExpectProblem(HttpStatusCode.NotFound, "product.not_found");
    }

    [Fact]
    public async Task A_new_logo_replaces_the_old_file()
    {
        var company = await _m.CompanyAsync("retailer");

        var first = await company.Http.PutAsync("/api/v1/companies/me/logo", Form(Png(300), "logo.png", field: "file")).Expect(HttpStatusCode.OK);
        var second = await company.Http.PutAsync("/api/v1/companies/me/logo", Form(Png(400), "logo2.png", field: "file")).Expect(HttpStatusCode.OK);

        var firstKey = first.Str("logoUrl")[InMemoryFileStorage.BaseUrl.Length..];
        var secondKey = second.Str("logoUrl")[InMemoryFileStorage.BaseUrl.Length..];
        Assert.False(_factory.Files.Objects.ContainsKey(firstKey));
        Assert.True(_factory.Files.Objects.ContainsKey(secondKey));
    }

    private static byte[] Png(int size)
    {
        var bytes = new byte[size];
        PngHeader.CopyTo(bytes, 0);
        return bytes;
    }

    private static MultipartFormDataContent Form(byte[] file, string fileName, params (string Name, string Value)[] fields) =>
        Form(file, fileName, "file", fields);

    private static MultipartFormDataContent Form(byte[] file, string fileName, string field, params (string Name, string Value)[] fields)
    {
        var form = new MultipartFormDataContent();
        var content = new ByteArrayContent(file);
        content.Headers.ContentType = new MediaTypeHeaderValue("image/png");   // a lie for the SVG test - and ignored
        form.Add(content, field, fileName);
        foreach (var (name, value) in fields) form.Add(new StringContent(value), name);
        return form;
    }
}
