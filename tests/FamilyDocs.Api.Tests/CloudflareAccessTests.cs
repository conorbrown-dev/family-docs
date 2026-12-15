using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using FamilyDocs.Api.Security;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace FamilyDocs.Api.Tests;

public sealed class CloudflareAccessTests : IDisposable
{
    private const string Team = "testteam.cloudflareaccess.com";
    private const string Issuer = "https://" + Team;
    private const string Audience = "test-audience-tag";
    private const string EditorSecret = "a-test-secret-that-is-at-least-32-bytes-long";

    private readonly TempFolder _folder = new();
    private readonly RsaSecurityKey _teamKey = NewKey("key-1");
    private readonly FakeCerts _certs = new();
    private readonly List<IDisposable> _apps = [];

    public CloudflareAccessTests() => _certs.Keys.Add(_teamKey);

    public void Dispose()
    {
        foreach (var app in _apps) app.Dispose();
        _folder.Dispose();
    }

    [Fact]
    public async Task Good_token_is_accepted_and_names_the_member()
    {
        var client = App();

        var member = await (await Get(client, "/api/me", Token())).Content.ReadFromJsonAsync<FamilyMember>();

        Assert.Equal(new FamilyMember("sam@example.com", "Sam"), member);
        Assert.Equal($"{Issuer}/cdn-cgi/access/certs", _certs.LastUrl);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("garbage")]
    [InlineData("other key, same key id")]
    [InlineData("unknown key id")]
    [InlineData("wrong issuer")]
    [InlineData("wrong audience")]
    [InlineData("expired")]
    [InlineData("no expiry")]
    [InlineData("unsigned")]
    [InlineData("HS256")]
    [InlineData("tampered")]
    public async Task Bad_token_is_refused(string problem)
    {
        var client = App();

        var token = problem switch
        {
            "missing" => null,
            "garbage" => "not.a.token",
            "other key, same key id" => Token(key: NewKey("key-1")),
            "unknown key id" => Token(key: NewKey("key-9")),
            "wrong issuer" => Token(issuer: "https://someoneelse.cloudflareaccess.com"),
            "wrong audience" => Token(audience: "another-application"),
            "expired" => Token(expires: DateTime.UtcNow.AddMinutes(-5)),
            "no expiry" => Token(expires: null, omitExpiry: true),
            "unsigned" => new JsonWebTokenHandler().CreateToken(
                JsonSerializer.Serialize(new { iss = Issuer, aud = Audience, exp = InAnHour() })),
            "HS256" => new JsonWebTokenHandler().CreateToken(
                JsonSerializer.Serialize(new { iss = Issuer, aud = Audience, exp = InAnHour() }),
                new SigningCredentials(
                    new SymmetricSecurityKey(RandomNumberGenerator.GetBytes(32)) { KeyId = "key-1" },
                    SecurityAlgorithms.HmacSha256)),
            "tampered" => Tamper(Token()),
            _ => throw new ArgumentOutOfRangeException(nameof(problem)),
        };

        Assert.Equal(HttpStatusCode.Unauthorized, (await Get(client, "/api/me", token)).StatusCode);
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/api/health")]
    [InlineData("/api/documents")]
    [InlineData("/api/documents/Budget.xlsx/download")]
    [InlineData("/no/such/page")]
    public async Task Everything_else_needs_a_token(string path)
    {
        var client = App();

        Assert.Equal(HttpStatusCode.Unauthorized, (await Get(client, path, null)).StatusCode);
    }

    [Fact]
    public async Task Email_header_alone_gets_nowhere()
    {
        var client = App();
        client.DefaultRequestHeaders.Add("Cf-Access-Authenticated-User-Email", "sam@example.com");

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/me")).StatusCode);
    }

    [Fact]
    public async Task Rotated_key_is_picked_up()
    {
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(DateTimeOffset.UtcNow);
        var client = App(clock: clock);
        Assert.Equal(HttpStatusCode.OK, (await Get(client, "/api/me", Token())).StatusCode);

        var newKey = NewKey("key-2");
        _certs.Keys.Add(newKey);
        clock.Advance(TimeSpan.FromMinutes(2));

        Assert.Equal(HttpStatusCode.OK, (await Get(client, "/api/me", Token(key: newKey))).StatusCode);
        Assert.Equal(2, _certs.Requests);
    }

    [Fact]
    public async Task Unknown_key_ids_dont_hammer_cloudflare()
    {
        var client = App();

        for (var i = 0; i < 5; i++) await Get(client, "/api/me", Token(key: NewKey($"made-up-{i}")));

        Assert.Equal(1, _certs.Requests);
    }

    [Fact]
    public async Task Refuses_everyone_when_the_keys_cant_be_fetched()
    {
        _certs.Down = true;
        var client = App();

        Assert.Equal(HttpStatusCode.Unauthorized, (await Get(client, "/api/me", Token())).StatusCode);
    }

    [Fact]
    public async Task Document_server_can_fetch_a_file_with_only_its_signed_link()
    {
        await File.WriteAllTextAsync(Path.Combine(_folder.Path, "notes.txt"), "hello");
        var client = App();
        var (expires, sig) = new FileLinkSigner(EditorSecret, TimeProvider.System)
            .Sign("notes.txt", TimeSpan.FromHours(1));

        var good = await client.GetAsync($"/editor-files/notes.txt?expires={expires}&sig={sig}");
        var bad = await client.GetAsync($"/editor-files/notes.txt?expires={expires}&sig=wrong");

        Assert.Equal("hello", await good.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Unauthorized, bad.StatusCode);
    }

    [Fact]
    public async Task Document_server_can_call_back_with_only_its_own_token()
    {
        await File.WriteAllTextAsync(Path.Combine(_folder.Path, "notes.txt"), "hello");
        var client = App();
        var token = new Hs256Jwt(EditorSecret).Sign(new { status = 1, key = "abc" });

        var good = await client.PostAsJsonAsync("/editor-callback/notes.txt", new { token });
        var bad = await client.PostAsJsonAsync("/editor-callback/notes.txt", new { status = 1 });

        Assert.Equal("""{"error":0}""", await good.Content.ReadAsStringAsync());
        Assert.Equal("""{"error":1}""", await bad.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Without_settings_local_requests_work_and_the_email_header_is_ignored()
    {
        var client = App(team: "", audience: "");
        client.DefaultRequestHeaders.Add("Cf-Access-Authenticated-User-Email", "sam@example.com");

        var member = await client.GetFromJsonAsync<FamilyMember>("/api/me");

        Assert.Equal(new FamilyMember("local", "Family"), member);
    }

    [Theory]
    [InlineData("Cf-Ray")]
    [InlineData("Cf-Connecting-IP")]
    [InlineData("Cf-Access-Jwt-Assertion")]
    public async Task Without_settings_requests_through_cloudflare_are_refused(string header)
    {
        var client = App(team: "", audience: "");
        client.DefaultRequestHeaders.Add(header, "x");

        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/documents")).StatusCode);
    }

    [Theory]
    [InlineData(Team, "")]
    [InlineData("", Audience)]
    [InlineData("http://testteam.cloudflareaccess.com", Audience)]
    [InlineData("testteam", Audience)]
    public void Bad_settings_are_refused(string team, string audience)
    {
        var options = new CloudflareAccessOptions { TeamDomain = team, Audience = audience };

        Assert.Throws<InvalidOperationException>(options.Validate);
    }

    [Theory]
    [InlineData(Team)]
    [InlineData(Issuer + "/")]
    public void Team_domain_may_be_written_with_or_without_https(string team)
    {
        Assert.Equal(Issuer, new CloudflareAccessOptions { TeamDomain = team }.Issuer);
    }

    private HttpClient App(string team = Team, string audience = Audience, TimeProvider? clock = null)
    {
        var app = new WebApplicationFactory<Program>().WithWebHostBuilder(web =>
        {
            web.UseSetting("Storage:Root", _folder.Path);
            web.UseSetting("EuroOffice:JwtSecret", EditorSecret);
            web.UseSetting("CloudflareAccess:TeamDomain", team);
            web.UseSetting("CloudflareAccess:Audience", audience);
            web.ConfigureTestServices(services =>
            {
                services.AddHttpClient(AccessSigningKeys.HttpClientName)
                    .ConfigurePrimaryHttpMessageHandler(() => _certs);
                if (clock is not null) services.AddSingleton(clock);
            });
        });
        _apps.Add(app);
        return app.CreateClient();
    }

    private static Task<HttpResponseMessage> Get(HttpClient client, string path, string? token)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (token is not null) request.Headers.Add(AccessMiddleware.TokenHeader, token);
        return client.SendAsync(request);
    }

    private static RsaSecurityKey NewKey(string id) => new(RSA.Create(2048)) { KeyId = id };

    private static long InAnHour() => DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds();

    private string Token(
        RsaSecurityKey? key = null, string issuer = Issuer, string audience = Audience,
        DateTime? expires = null, bool omitExpiry = false)
    {
        var claims = new Dictionary<string, object>
        {
            ["iss"] = issuer,
            ["aud"] = new[] { audience },
            ["email"] = "Sam@example.com",
        };
        if (!omitExpiry)
            claims["exp"] = new DateTimeOffset(expires ?? DateTime.UtcNow.AddHours(1)).ToUnixTimeSeconds();

        var handler = new JsonWebTokenHandler { SetDefaultTimesOnTokenCreation = false };
        return handler.CreateToken(
            JsonSerializer.Serialize(claims),
            new SigningCredentials(key ?? _teamKey, SecurityAlgorithms.RsaSha256));
    }

    private static string Tamper(string token)
    {
        var parts = token.Split('.');
        var payload = Base64UrlEncoder.Decode(parts[1]).Replace("Sam@example.com", "Eve@example.com");
        return $"{parts[0]}.{Base64UrlEncoder.Encode(payload)}.{parts[2]}";
    }

    /// <summary>Stands in for the team's /cdn-cgi/access/certs.</summary>
    private sealed class FakeCerts : HttpMessageHandler
    {
        public List<RsaSecurityKey> Keys { get; } = [];
        public bool Down { get; set; }
        public int Requests { get; private set; }
        public string? LastUrl { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests++;
            LastUrl = request.RequestUri!.ToString();
            if (Down) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));

            var keys = Keys.Select(k =>
            {
                var p = k.Rsa.ExportParameters(false);
                return new
                {
                    kty = "RSA", use = "sig", alg = "RS256", kid = k.KeyId,
                    n = Base64UrlEncoder.Encode(p.Modulus), e = Base64UrlEncoder.Encode(p.Exponent),
                };
            });
            return Task.FromResult(new HttpResponseMessage { Content = JsonContent.Create(new { keys }) });
        }

        // The factory disposes handlers with the app; this one holds nothing.
        protected override void Dispose(bool disposing) { }
    }
}
