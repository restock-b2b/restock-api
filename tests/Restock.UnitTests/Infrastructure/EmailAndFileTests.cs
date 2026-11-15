using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Restock.Application.Common;
using Restock.Infrastructure.Messaging;

namespace Restock.UnitTests.Infrastructure;

public sealed class ImageFilesTests
{
    [Fact]
    public void Recognises_jpeg_png_and_webp_by_their_first_bytes()
    {
        Assert.Equal("image/jpeg", ImageFiles.Detect([0xFF, 0xD8, 0xFF, 0xE0])?.ContentType);
        Assert.Equal("image/png", ImageFiles.Detect([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A])?.ContentType);
        Assert.Equal("image/webp", ImageFiles.Detect("RIFF\0\0\0\0WEBPVP8 "u8)?.ContentType);
    }

    [Theory]
    [InlineData("<svg xmlns=\"http://www.w3.org/2000/svg\"><script>alert(1)</script></svg>")]   // can run script
    [InlineData("GIF89a......")]
    [InlineData("just a text file renamed to photo.png")]
    [InlineData("")]
    public void Refuses_everything_else_whatever_it_is_called(string content) =>
        Assert.Null(ImageFiles.Detect(Encoding.UTF8.GetBytes(content)));

    [Fact]
    public async Task Stops_reading_as_soon_as_the_limit_is_passed()
    {
        var (data, error) = await ImageFiles.ReadAsync(new MemoryStream(new byte[ImageFiles.MaxBytes + 1]), default);
        Assert.Null(data);
        Assert.Equal(FileErrors.TooLarge, error);
    }
}

public sealed class ResendEmailTransportTests
{
    [Fact]
    public async Task Posts_the_email_to_resend_with_auth_and_an_idempotency_key()
    {
        var handler = new RecordingHandler(HttpStatusCode.OK, """{"id":"re_123"}""");
        var transport = Transport(handler);
        var message = new EmailMessage(Guid.CreateVersion7(), "shop@test.ge", "Your order", "It is on its way.");

        await transport.SendAsync(message, default);

        var request = handler.Request!;
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("https://api.resend.com/emails", request.RequestUri!.ToString());
        Assert.Equal("Bearer re_test_key", request.Headers.Authorization!.ToString());
        Assert.Equal(message.Id.ToString(), Assert.Single(request.Headers.GetValues("Idempotency-Key")));

        var body = JsonDocument.Parse(handler.Body!).RootElement;
        Assert.Equal("Restock <noreply@restock.ge>", body.GetProperty("from").GetString());
        Assert.Equal("shop@test.ge", body.GetProperty("to")[0].GetString());
        Assert.Equal("Your order", body.GetProperty("subject").GetString());
        Assert.Equal("It is on its way.", body.GetProperty("text").GetString());
    }

    [Fact]
    public async Task A_refusal_carries_resends_own_reason()
    {
        var transport = Transport(new RecordingHandler(HttpStatusCode.UnprocessableEntity,
            """{"statusCode":422,"name":"validation_error","message":"The restock.ge domain is not verified."}"""));

        var ex = await Assert.ThrowsAsync<EmailDeliveryException>(() =>
            transport.SendAsync(new EmailMessage(Guid.NewGuid(), "a@b.ge", "s", "b"), default));

        Assert.Contains("422", ex.Message);
        Assert.Contains("domain is not verified", ex.Message);
    }

    private static ResendEmailTransport Transport(RecordingHandler handler)
    {
        var options = new EmailOptions { From = "Restock <noreply@restock.ge>", Resend = new() { ApiKey = "re_test_key" } };
        var client = new HttpClient(handler);
        ResendEmailTransport.Configure(client, options);
        return new ResendEmailTransport(client, Options.Create(options), NullLogger<ResendEmailTransport>.Instance);
    }

    private sealed class RecordingHandler(HttpStatusCode status, string responseBody) : HttpMessageHandler
    {
        public HttpRequestMessage? Request { get; private set; }
        public string? Body { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Request = request;
            Body = await request.Content!.ReadAsStringAsync(ct);
            return new HttpResponseMessage(status) { Content = new StringContent(responseBody, Encoding.UTF8, "application/json") };
        }
    }
}
