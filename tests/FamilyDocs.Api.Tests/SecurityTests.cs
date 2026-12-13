using FamilyDocs.Api.Security;
using Microsoft.Extensions.Time.Testing;

namespace FamilyDocs.Api.Tests;

public class SecurityTests
{
    private const string Secret = "a-test-secret-that-is-at-least-32-bytes-long";

    [Fact]
    public void Jwt_round_trips()
    {
        var jwt = new Hs256Jwt(Secret);

        var payload = jwt.Verify(jwt.Sign(new { status = 2, key = "abc" }));

        Assert.NotNull(payload);
        Assert.Equal(2, payload!["status"]!.GetValue<int>());
    }

    [Fact]
    public void Jwt_signed_with_another_secret_is_rejected()
    {
        var token = new Hs256Jwt(Secret + "-other").Sign(new { status = 2 });

        Assert.Null(new Hs256Jwt(Secret).Verify(token));
    }

    [Fact]
    public void Expired_jwt_is_rejected()
    {
        var jwt = new Hs256Jwt(Secret);
        var token = jwt.Sign(new { exp = DateTimeOffset.UtcNow.AddMinutes(-1).ToUnixTimeSeconds() });

        Assert.Null(jwt.Verify(token));
    }

    [Fact]
    public void Short_secret_is_refused()
    {
        Assert.Throws<ArgumentException>(() => new Hs256Jwt("too-short"));
    }

    [Fact]
    public void File_link_is_valid_until_it_expires()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.Parse("2026-12-13T12:00:00Z"));
        var links = new FileLinkSigner(Secret, clock);
        var (expires, sig) = links.Sign("Budget.xlsx", TimeSpan.FromHours(1));

        Assert.True(links.IsValid("Budget.xlsx", expires, sig));
        Assert.False(links.IsValid("Other.xlsx", expires, sig));

        clock.Advance(TimeSpan.FromHours(2));
        Assert.False(links.IsValid("Budget.xlsx", expires, sig));
    }
}
