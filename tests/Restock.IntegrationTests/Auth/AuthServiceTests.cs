using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Restock.Application.Abstractions;
using Restock.Application.Auth;
using Restock.Application.Common;
using Restock.Domain.Entities;
using Restock.Domain.Enums;

namespace Restock.IntegrationTests.Auth;

[Collection(DatabaseCollection.Name)]
public sealed class AuthServiceTests(TestDatabase database) : IDisposable
{
    private const string Password = "Correct-Horse-9";
    private static readonly ClientInfo Browser = new(IPAddress.Loopback, "Mozilla/5.0 (Windows NT 10.0) Chrome/130.0");

    private readonly FakeTimeProvider _clock = new(DateTimeOffset.UtcNow);
    private ServiceProvider? _services;
    private ServiceProvider Services => _services ??= database.BuildServices(_clock);

    public void Dispose() => _services?.Dispose();

    // ------------------------------------------------------------------ login

    [Fact]
    public async Task Login_succeeds_with_correct_password_and_ignores_email_case()
    {
        var email = await RegisterAsync();

        var result = await Auth(a => a.LoginAsync(new(email.ToUpperInvariant(), Password), Browser));

        Assert.True(result.IsSuccess, result.Error?.Code);
        Assert.Contains("retailer_admin", result.Value.User.Roles);
        Assert.Contains("orders.create", result.Value.User.Permissions);
        Assert.Equal(CompanyStatus.Pending, result.Value.User.Company.Status);
    }

    [Fact]
    public async Task Login_fails_identically_for_a_wrong_password_and_an_unknown_email()
    {
        var email = await RegisterAsync();

        var wrongPassword = await Auth(a => a.LoginAsync(new(email, "wrong-password"), Browser));
        var unknownEmail = await Auth(a => a.LoginAsync(new($"nobody-{Guid.NewGuid():N}@test.ge", Password), Browser));

        // Same error for both, so the response does not reveal which emails are registered.
        Assert.Equal(AuthErrors.InvalidCredentials, wrongPassword.Error);
        Assert.Equal(AuthErrors.InvalidCredentials, unknownEmail.Error);
    }

    [Fact]
    public async Task Five_wrong_passwords_lock_the_account_until_the_lockout_expires()
    {
        var email = await RegisterAsync();
        for (var i = 0; i < 5; i++)
            await Auth(a => a.LoginAsync(new(email, "wrong-password"), Browser));

        var whileLocked = await Auth(a => a.LoginAsync(new(email, Password), Browser));
        _clock.Advance(TimeSpan.FromMinutes(16));
        var afterLockout = await Auth(a => a.LoginAsync(new(email, Password), Browser));

        Assert.Equal(AuthErrors.AccountLocked, whileLocked.Error);   // even the right password is refused
        Assert.True(afterLockout.IsSuccess);
    }

    // ----------------------------------------------------------- registration

    [Fact]
    public async Task Register_rejects_a_tax_id_that_is_already_taken()
    {
        var taxId = NewTaxId();
        await RegisterAsync(taxId);

        var second = await Auth(a => a.RegisterAsync(Command($"other-{Guid.NewGuid():N}@test.ge", taxId)));

        Assert.Equal(AuthErrors.TaxIdTaken, second.Error);
    }

    [Fact]
    public async Task Register_returns_field_errors_for_invalid_input()
    {
        var result = await Auth(a => a.RegisterAsync(Command("not-an-email", "12") with { CompanyType = null }));

        var errors = Assert.IsType<ValidationError>(result.Error).Errors;
        Assert.Contains(nameof(RegisterCommand.Email), errors.Keys);
        Assert.Contains(nameof(RegisterCommand.TaxId), errors.Keys);
        Assert.Contains(nameof(RegisterCommand.CompanyType), errors.Keys);
    }

    // --------------------------------------------------------------- rotation

    [Fact]
    public async Task Refresh_rotates_the_token_and_links_the_old_row_to_the_new_one()
    {
        var login = await LoginAsync();

        var refreshed = await Auth(a => a.RefreshAsync(login.RefreshToken, Browser));

        Assert.True(refreshed.IsSuccess);
        Assert.NotEqual(login.RefreshToken, refreshed.Value.RefreshToken);
        var rows = await FamilyOf(login.RefreshToken);
        var old = rows.Single(r => r.RevokedAt != null);
        var live = rows.Single(r => r.RevokedAt == null);
        Assert.Equal(RevokeReason.Rotated, old.RevokedReason);
        Assert.Equal(live.Id, old.ReplacedById);
    }

    [Fact]
    public async Task Replay_inside_the_grace_window_is_treated_as_a_second_tab_not_theft()
    {
        var login = await LoginAsync();
        var refreshed = await Auth(a => a.RefreshAsync(login.RefreshToken, Browser));

        _clock.Advance(TimeSpan.FromSeconds(3));
        var replay = await Auth(a => a.RefreshAsync(login.RefreshToken, Browser));
        var userContinues = await Auth(a => a.RefreshAsync(refreshed.Value.RefreshToken, Browser));

        Assert.Equal(AuthErrors.ConcurrentRefresh, replay.Error);
        Assert.True(userContinues.IsSuccess, "the session must survive a concurrent refresh");
    }

    [Fact]
    public async Task Replay_after_the_grace_window_revokes_the_whole_family()
    {
        var login = await LoginAsync();
        var refreshed = await Auth(a => a.RefreshAsync(login.RefreshToken, Browser));

        _clock.Advance(TimeSpan.FromSeconds(30));
        var attacker = await Auth(a => a.RefreshAsync(login.RefreshToken, Browser));
        var victim = await Auth(a => a.RefreshAsync(refreshed.Value.RefreshToken, Browser));

        Assert.Equal(AuthErrors.RefreshTokenReused, attacker.Error);
        Assert.Equal(AuthErrors.RefreshTokenReused, victim.Error);
        var rows = await FamilyOf(login.RefreshToken);
        Assert.All(rows, r => Assert.NotNull(r.RevokedAt));
        Assert.Contains(rows, r => r.RevokedReason == RevokeReason.ReuseDetected);
    }

    [Fact]
    public async Task Two_simultaneous_refreshes_produce_exactly_one_successor()
    {
        var login = await LoginAsync();

        var results = await Task.WhenAll(
            Auth(a => a.RefreshAsync(login.RefreshToken, Browser)),
            Auth(a => a.RefreshAsync(login.RefreshToken, Browser)));

        Assert.Single(results, r => r.IsSuccess);
        Assert.Single(results, r => r.Error == AuthErrors.ConcurrentRefresh);
        Assert.Single(await FamilyOf(login.RefreshToken), r => r.RevokedAt == null);
    }

    [Fact]
    public async Task Expired_refresh_token_is_rejected()
    {
        var login = await LoginAsync();
        _clock.Advance(TimeSpan.FromDays(31));

        var result = await Auth(a => a.RefreshAsync(login.RefreshToken, Browser));

        Assert.Equal(AuthErrors.InvalidRefreshToken, result.Error);
    }

    // ------------------------------------------------------- logout / sessions

    [Fact]
    public async Task Logout_all_revokes_every_session_and_rotates_the_security_stamp()
    {
        var email = await RegisterAsync();
        var pc = (await Auth(a => a.LoginAsync(new(email, Password), Browser))).Value;
        var phone = (await Auth(a => a.LoginAsync(new(email, Password), Browser))).Value;
        var stampBefore = await StampOf(pc.User.Id);

        await Auth(async a => { await a.LogoutAllAsync(pc.User.Id); return true; });

        Assert.NotEqual(stampBefore, await StampOf(pc.User.Id));
        Assert.False((await Auth(a => a.RefreshAsync(pc.RefreshToken, Browser))).IsSuccess);
        Assert.False((await Auth(a => a.RefreshAsync(phone.RefreshToken, Browser))).IsSuccess);
    }

    [Fact]
    public async Task Sessions_lists_one_entry_per_device_and_marks_the_current_one()
    {
        var email = await RegisterAsync();
        var pc = (await Auth(a => a.LoginAsync(new(email, Password), Browser))).Value;
        await Auth(a => a.LoginAsync(new(email, Password), new ClientInfo(IPAddress.Loopback, "Mozilla/5.0 (iPhone) Safari/604.1")));

        var sessions = await Auth(a => a.ListSessionsAsync(pc.User.Id, pc.RefreshToken));

        Assert.Equal(2, sessions.Count);
        Assert.Equal("Chrome / Windows", Assert.Single(sessions, s => s.IsCurrent).DeviceLabel);
        Assert.Equal("Safari / iOS", Assert.Single(sessions, s => !s.IsCurrent).DeviceLabel);
    }

    // ---------------------------------------------------------------- helpers

    private async Task<string> RegisterAsync(string? taxId = null)
    {
        var email = $"user-{Guid.NewGuid():N}@test.ge";
        var result = await Auth(a => a.RegisterAsync(Command(email, taxId ?? NewTaxId())));
        Assert.True(result.IsSuccess, result.Error?.Code);
        return email;
    }

    private async Task<AuthSession> LoginAsync()
    {
        var email = await RegisterAsync();
        var result = await Auth(a => a.LoginAsync(new(email, Password), Browser));
        Assert.True(result.IsSuccess, result.Error?.Code);
        return result.Value;
    }

    private static RegisterCommand Command(string email, string taxId) =>
        new("Test Retail LLC", null, taxId, CompanyType.Retailer, null, "Test", "User", email, Password);

    private static string NewTaxId() => Random.Shared.NextInt64(10_000_000_000, 99_999_999_999).ToString();

    /// <summary>Each call gets its own scope (and DbContext), like a separate HTTP request.</summary>
    private async Task<T> Auth<T>(Func<IAuthService, Task<T>> action)
    {
        await using var scope = Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<IAuthService>());
    }

    private async Task<T> Db<T>(Func<IApplicationDbContext, Task<T>> query)
    {
        await using var scope = Services.CreateAsyncScope();
        return await query(scope.ServiceProvider.GetRequiredService<IApplicationDbContext>());
    }

    private Task<Guid> StampOf(Guid userId) =>
        Db(db => db.Users.Where(u => u.Id == userId).Select(u => u.SecurityStamp).SingleAsync());

    private Task<List<RefreshToken>> FamilyOf(string rawToken) => Db(async db =>
    {
        var hash = Services.GetRequiredService<ITokenService>().HashToken(rawToken);
        var family = await db.RefreshTokens.Where(t => t.TokenHash == hash).Select(t => t.FamilyId).SingleAsync();
        return await db.RefreshTokens.AsNoTracking().Where(t => t.FamilyId == family).ToListAsync();
    });
}
