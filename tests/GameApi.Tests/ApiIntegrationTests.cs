using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using GameApi.Data;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace GameApi.Tests;

public sealed class ApiIntegrationTests : IClassFixture<ApiIntegrationTests.TestAppFactory>
{
    private readonly HttpClient _client;

    public ApiIntegrationTests(TestAppFactory factory)
    {
        _client = factory.CreateClient();
    }

    [Fact]
    public async Task Register_Returns201_AndDuplicateReturns409()
    {
        var username = $"user_{Guid.NewGuid():N}"[..20];
        var payload = new { username, password = "Password123!" };

        var first = await _client.PostAsJsonAsync("/api/auth/register", payload);
        var second = await _client.PostAsJsonAsync("/api/auth/register", payload);

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
    }

    [Fact]
    public async Task Login_ReturnsToken_AndMeRequiresBearer()
    {
        var username = $"user_{Guid.NewGuid():N}"[..20];
        const string password = "Password123!";
        await _client.PostAsJsonAsync("/api/auth/register", new { username, password });

        var login = await _client.PostAsJsonAsync("/api/auth/login", new { username, password });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var body = await login.Content.ReadFromJsonAsync<LoginBody>();
        Assert.NotNull(body);
        Assert.False(string.IsNullOrWhiteSpace(body!.Token));
        Assert.Equal(username, body.Username);

        var meNoAuth = await _client.GetAsync("/api/auth/me");
        Assert.Equal(HttpStatusCode.Unauthorized, meNoAuth.StatusCode);

        using var req = new HttpRequestMessage(HttpMethod.Get, "/api/auth/me");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", body.Token);
        var me = await _client.SendAsync(req);
        Assert.Equal(HttpStatusCode.OK, me.StatusCode);
        var meBody = await me.Content.ReadFromJsonAsync<AccountBody>();
        Assert.NotNull(meBody);
        Assert.Equal(username, meBody!.Username);
    }

    [Fact]
    public async Task Login_WrongPassword_Returns401()
    {
        var username = $"user_{Guid.NewGuid():N}"[..20];
        await _client.PostAsJsonAsync("/api/auth/register", new { username, password = "Password123!" });

        var login = await _client.PostAsJsonAsync("/api/auth/login", new { username, password = "WrongPassword!" });
        Assert.Equal(HttpStatusCode.Unauthorized, login.StatusCode);
    }

    [Fact]
    public async Task Characters_RequireJwt_AndRejectInvalidJwt()
    {
        var noAuth = await _client.GetAsync("/api/characters");
        Assert.Equal(HttpStatusCode.Unauthorized, noAuth.StatusCode);

        using var req = new HttpRequestMessage(HttpMethod.Get, "/api/characters");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "invalid.token.value");
        var bad = await _client.SendAsync(req);
        Assert.Equal(HttpStatusCode.Unauthorized, bad.StatusCode);
    }

    [Fact]
    public async Task Characters_Crud_AndOwnership_AreEnforced()
    {
        var userA = await RegisterAndLoginAsync("usera");
        var userB = await RegisterAndLoginAsync("userb");

        var create = await SendJsonAsync(HttpMethod.Post, "/api/characters", userA.Token, new { name = "HeroA", @class = "Warrior" });
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var created = await create.Content.ReadFromJsonAsync<CharacterBody>();
        Assert.NotNull(created);
        Assert.Equal(userA.AccountId, created!.AccountId);

        var listA = await SendAsync(HttpMethod.Get, "/api/characters", userA.Token);
        Assert.Equal(HttpStatusCode.OK, listA.StatusCode);
        var charsA = await listA.Content.ReadFromJsonAsync<List<CharacterBody>>();
        Assert.NotNull(charsA);
        Assert.Contains(charsA!, c => c.Id == created.Id);

        var listB = await SendAsync(HttpMethod.Get, "/api/characters", userB.Token);
        Assert.Equal(HttpStatusCode.OK, listB.StatusCode);
        var charsB = await listB.Content.ReadFromJsonAsync<List<CharacterBody>>();
        Assert.NotNull(charsB);
        Assert.DoesNotContain(charsB!, c => c.Id == created.Id);

        var getByB = await SendAsync(HttpMethod.Get, $"/api/characters/{created.Id}", userB.Token);
        Assert.Equal(HttpStatusCode.NotFound, getByB.StatusCode);

        var putByB = await SendJsonAsync(HttpMethod.Put, $"/api/characters/{created.Id}", userB.Token, new { name = "Hack", @class = "Mage", level = 2, hp = 10 });
        Assert.Equal(HttpStatusCode.NotFound, putByB.StatusCode);

        var delByB = await SendAsync(HttpMethod.Delete, $"/api/characters/{created.Id}", userB.Token);
        Assert.Equal(HttpStatusCode.NotFound, delByB.StatusCode);

        var putByA = await SendJsonAsync(HttpMethod.Put, $"/api/characters/{created.Id}", userA.Token, new { name = "HeroA2", @class = "Mage", level = 7, hp = 250 });
        Assert.Equal(HttpStatusCode.OK, putByA.StatusCode);

        var delByA = await SendAsync(HttpMethod.Delete, $"/api/characters/{created.Id}", userA.Token);
        Assert.Equal(HttpStatusCode.NoContent, delByA.StatusCode);

        var delAgain = await SendAsync(HttpMethod.Delete, $"/api/characters/{created.Id}", userA.Token);
        Assert.Equal(HttpStatusCode.NotFound, delAgain.StatusCode);
    }

    [Fact]
    public async Task CreateCharacter_InvalidInput_Returns400()
    {
        var user = await RegisterAndLoginAsync("valid");
        var res = await SendJsonAsync(HttpMethod.Post, "/api/characters", user.Token, new { name = "", @class = "InvalidClass" });
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    private async Task<(string Token, int AccountId)> RegisterAndLoginAsync(string prefix)
    {
        var username = $"{prefix}_{Guid.NewGuid():N}"[..24];
        const string password = "Password123!";
        var reg = await _client.PostAsJsonAsync("/api/auth/register", new { username, password });
        reg.EnsureSuccessStatusCode();
        var regBody = await reg.Content.ReadFromJsonAsync<AccountBody>();
        var login = await _client.PostAsJsonAsync("/api/auth/login", new { username, password });
        login.EnsureSuccessStatusCode();
        var loginBody = await login.Content.ReadFromJsonAsync<LoginBody>();
        return (loginBody!.Token, regBody!.Id);
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, string token)
    {
        using var req = new HttpRequestMessage(method, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await _client.SendAsync(req);
    }

    private async Task<HttpResponseMessage> SendJsonAsync(HttpMethod method, string url, string token, object payload)
    {
        using var req = new HttpRequestMessage(method, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        req.Content = JsonContent.Create(payload);
        return await _client.SendAsync(req);
    }

    private sealed record LoginBody(string Token, string Username);
    private sealed record AccountBody(int Id, string Username);
    private sealed record CharacterBody(int Id, string Name, string Class, int Level, int Hp, int AccountId);

    public sealed class TestAppFactory : WebApplicationFactory<Program>
    {
        private readonly string _dbName = $"testdb_{Guid.NewGuid():N}";

        protected override void ConfigureWebHost(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder)
        {
            builder.UseSetting("ConnectionStrings:Default", "Server=127.0.0.1;Port=3306;Database=test;User=root;Password=test;");
            builder.UseSetting("Jwt:Key", "test_jwt_key_for_integration_tests_32bytes!");

            builder.ConfigureServices(services =>
            {
                var descriptors = services
                    .Where(d => d.ServiceType == typeof(DbContextOptions<AppDbContext>)
                        || d.ServiceType == typeof(AppDbContext)
                        || d.ServiceType.FullName?.Contains("DbContextOptions") == true
                        || d.ServiceType.FullName?.Contains("IDbContextOptionsConfiguration") == true)
                    .ToList();
                foreach (var d in descriptors) services.Remove(d);

                services.AddDbContext<AppDbContext>(options => options.UseInMemoryDatabase(_dbName));
            });
        }
    }
}
