using System.Diagnostics;
using Restock.Infrastructure.Security;

namespace Restock.UnitTests.Infrastructure;

public sealed class PasswordHasherTests
{
    private readonly BCryptPasswordHasher _hasher = new();

    [Fact]
    public void Verifies_the_password_it_hashed_and_rejects_others()
    {
        var hash = _hasher.Hash("Correct-Horse-9");

        Assert.True(_hasher.Verify("Correct-Horse-9", hash));
        Assert.False(_hasher.Verify("correct-horse-9", hash));
    }

    [Fact]
    public void Hashes_the_same_password_differently_each_time()
    {
        Assert.NotEqual(_hasher.Hash("Correct-Horse-9"), _hasher.Hash("Correct-Horse-9"));
    }

    [Theory]
    [InlineData("!")]   // the placeholder of an invited user who has not set a password yet
    [InlineData("")]
    [InlineData("not-a-bcrypt-hash")]
    public void Rejects_a_value_that_is_not_a_hash_instead_of_throwing(string storedValue) =>
        Assert.False(_hasher.Verify("Correct-Horse-9", storedValue));

    [Fact]
    public void Spends_comparable_time_on_a_placeholder_and_on_a_real_hash()
    {
        // Answering instantly for a placeholder would let response timing reveal accounts that
        // were invited but never activated. The bound is loose: it only catches the instant path.
        var real = _hasher.Hash("Something-Else-1");
        var realTime = Time(() => _hasher.Verify("Correct-Horse-9", real));
        var placeholderTime = Time(() => _hasher.Verify("Correct-Horse-9", "!"));

        Assert.True(placeholderTime > realTime / 4, $"placeholder {placeholderTime.TotalMilliseconds} ms, real {realTime.TotalMilliseconds} ms");
    }

    private static TimeSpan Time(Action action)
    {
        var watch = Stopwatch.StartNew();
        action();
        return watch.Elapsed;
    }
}
