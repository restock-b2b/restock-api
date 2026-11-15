using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Restock.Application.Abstractions;

namespace Restock.Infrastructure.Messaging;

/// <summary>Email settings (configuration section <c>Email</c>).</summary>
public sealed class EmailOptions
{
    public const string SectionName = "Email";

    /// <summary>Sender, e.g. "Restock &lt;noreply@restock.ge&gt;". The domain must be verified in Resend.</summary>
    public string From { get; init; } = "Restock <onboarding@resend.dev>";

    public ResendOptions Resend { get; init; } = new();

    /// <summary>Settings of the Resend email API.</summary>
    public sealed class ResendOptions
    {
        /// <summary>Empty: emails are written to the log instead of sent.</summary>
        public string? ApiKey { get; init; }
    }
}

/// <summary>An email waiting to be delivered.</summary>
/// <param name="Id">A unique ID, sent to the provider as the idempotency key so a retried delivery is never sent twice.</param>
/// <param name="To">The recipient's address.</param>
/// <param name="Subject">The subject line.</param>
/// <param name="Body">The plain-text body.</param>
public sealed record EmailMessage(Guid Id, string To, string Subject, string Body);

/// <summary>Delivers one email. Resend in real use, the log in development without an API key.</summary>
internal interface IEmailTransport
{
    Task SendAsync(EmailMessage message, CancellationToken ct);
}

/// <summary>
/// What the application calls. Queues instead of sending, so a slow or failing email provider never
/// slows down or fails the request that triggered the email (registration, invitation, reset).
/// </summary>
internal sealed class QueuedEmailSender(EmailQueue queue) : IEmailSender
{
    public Task SendAsync(string to, string subject, string body, CancellationToken ct = default) =>
        queue.EnqueueAsync(new EmailMessage(Guid.CreateVersion7(), to, subject, body), ct).AsTask();
}

/// <summary>
/// The in-memory queue between request handlers and the delivery worker. Messages still queued
/// when the process stops are lost; a database outbox would make delivery durable.
/// </summary>
internal sealed class EmailQueue
{
    private readonly Channel<EmailMessage> _channel = Channel.CreateUnbounded<EmailMessage>(new UnboundedChannelOptions { SingleReader = true });
    public ValueTask EnqueueAsync(EmailMessage message, CancellationToken ct) => _channel.Writer.WriteAsync(message, ct);
    public IAsyncEnumerable<EmailMessage> ReadAllAsync(CancellationToken ct) => _channel.Reader.ReadAllAsync(ct);
}

/// <summary>
/// Sends queued emails in the background. Transient failures are retried by the HTTP resilience
/// pipeline; a permanent failure is logged and dropped. In-memory: emails queued at the moment the
/// process stops are lost - an outbox table would close that gap for production.
/// </summary>
internal sealed class EmailDispatcher(EmailQueue queue, IServiceScopeFactory scopes, ILogger<EmailDispatcher> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var message in queue.ReadAllAsync(stoppingToken))
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();   // fresh HttpClient from the factory each time
                await scope.ServiceProvider.GetRequiredService<IEmailTransport>().SendAsync(message, stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogError(ex, "Email {EmailId} to {To} could not be delivered: {Subject}", message.Id, message.To, message.Subject);
            }
        }
    }
}

/// <summary>Resend's HTTP API: POST /emails. https://resend.com/docs/api-reference/emails/send-email</summary>
internal sealed class ResendEmailTransport(HttpClient http, IOptions<EmailOptions> options, ILogger<ResendEmailTransport> log) : IEmailTransport
{
    public async Task SendAsync(EmailMessage message, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "emails")
        {
            Content = JsonContent.Create(new
            {
                from = options.Value.From,
                to = new[] { message.To },
                subject = message.Subject,
                text = message.Body,
            }),
        };
        // Same key on every retry, so a retried request can never deliver the email twice.
        request.Headers.Add("Idempotency-Key", message.Id.ToString());

        using var response = await http.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
        {
            var body = await response.Content.ReadAsStringAsync(ct);
            throw new EmailDeliveryException($"Resend answered {(int)response.StatusCode}: {ResendMessage(body)}");
        }
        var sent = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
        log.LogInformation("Email {EmailId} sent via Resend as {ResendId}", message.Id,
            sent.TryGetProperty("id", out var id) ? id.GetString() : "?");
    }

    private static string ResendMessage(string body)
    {
        try { return JsonDocument.Parse(body).RootElement.GetProperty("message").GetString() ?? body; }
        catch (Exception) { return body; }
    }

    internal static void Configure(HttpClient client, EmailOptions options)
    {
        client.BaseAddress = new Uri("https://api.resend.com/");
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", options.Resend.ApiKey);
    }
}

/// <summary>Development without an API key: the email goes to the log, links included, so flows can be followed.</summary>
internal sealed class LoggingEmailTransport(ILogger<LoggingEmailTransport> log) : IEmailTransport
{
    public Task SendAsync(EmailMessage message, CancellationToken ct)
    {
        log.LogInformation("EMAIL to {To}: {Subject}\n{Body}", message.To, message.Subject, message.Body);
        return Task.CompletedTask;
    }
}

/// <summary>The email provider refused a message, or could not be reached.</summary>
public sealed class EmailDeliveryException(string message) : Exception(message);
