using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using NUnit.Framework;
using SubscriptionService.Data;

namespace SubscriptionService.IntegrationTests;

public class SubscriptionApiTests
{
    private const string Password = "Lab-test-password";
    private ApiFactory factory = null!;
    private HttpClient client = null!;

    [SetUp]
    public void StartApi()
    {
        factory = new ApiFactory();
        client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost")
        });
    }

    [TearDown]
    public void StopApi()
    {
        client?.Dispose();
        factory?.Dispose();
    }

    [Test]
    public async Task RegistrationPersistsHashAndRejectsDuplicate()
    {
        var registered = await client.PostAsJsonAsync("/api/auth/register",
            new { email = "Owner@example.com", password = Password });
        Assert.That(registered.StatusCode, Is.EqualTo(HttpStatusCode.Created));
        var body = await registered.Content.ReadFromJsonAsync<JsonElement>();
        Assert.That(body.EnumerateObject().Select(property => property.Name),
            Is.EquivalentTo(new[] { "id", "email" }));

        using var scope = factory.Services.CreateScope();
        var user = await scope.ServiceProvider.GetRequiredService<AppDbContext>().Users.SingleAsync();
        Assert.That(user.Email, Is.EqualTo("owner@example.com"));
        Assert.That(user.PasswordHash, Is.Not.Empty.And.Not.EqualTo(Password));

        var duplicate = await client.PostAsJsonAsync("/api/auth/register",
            new { email = "owner@example.com", password = Password });
        var wrong = await client.PostAsJsonAsync("/api/auth/login",
            new { email = "owner@example.com", password = "wrong" });
        Assert.That(duplicate.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
        Assert.That(wrong.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
    }

    [Test]
    public async Task PaymentAppearsInHistoryAndPreventsDeletion()
    {
        await SignIn("owner@example.com");
        var id = await CreateSubscription();

        var payment = await client.PostAsJsonAsync("/api/payments", new { subscriptionId = id, amount = 300 });
        Assert.That(payment.StatusCode, Is.EqualTo(HttpStatusCode.Created));

        var history = await client.GetFromJsonAsync<JsonElement>("/api/payments/history");
        Assert.That(history.GetArrayLength(), Is.EqualTo(1));
        Assert.That(history[0].GetProperty("subscriptionId").GetGuid(), Is.EqualTo(id));

        var deletion = await client.DeleteAsync($"/api/subscriptions/{id}");
        Assert.That(deletion.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
    }

    [Test]
    public async Task OtherUserCannotSeeOrPayForSubscription()
    {
        Assert.That((await client.GetAsync("/api/subscriptions")).StatusCode,
            Is.EqualTo(HttpStatusCode.Unauthorized));

        await SignIn("owner@example.com");
        var id = await CreateSubscription();
        client.DefaultRequestHeaders.Authorization = null;
        await SignIn("other@example.com");

        Assert.That((await client.GetFromJsonAsync<JsonElement>("/api/subscriptions")).GetArrayLength(), Is.Zero);
        Assert.That((await client.GetAsync($"/api/subscriptions/{id}")).StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        Assert.That((await client.PostAsJsonAsync("/api/payments", new { subscriptionId = id, amount = 5 })).StatusCode,
            Is.EqualTo(HttpStatusCode.NotFound));
        var expenses = await client.GetFromJsonAsync<JsonElement>("/api/analytics/expenses");
        Assert.That(expenses.GetProperty("monthlyExpenses").GetDecimal(), Is.Zero);
    }

    [TestCase(-1)]
    [TestCase(366)]
    public async Task UpcomingPaymentEndpointValidatesDays(int days)
    {
        await SignIn("owner@example.com");
        Assert.That((await client.GetAsync($"/api/payments/upcoming?days={days}")).StatusCode,
            Is.EqualTo(HttpStatusCode.BadRequest));
    }

    [Test]
    public async Task UpdateDeactivateAndDeleteAnUnpaidSubscription()
    {
        await SignIn("owner@example.com");
        var id = await CreateSubscription();
        var url = $"/api/subscriptions/{id}";
        var updated = await client.PutAsJsonAsync(url,
            new { serviceName = "Video", price = 1200, billingPeriod = "yearly", nextPaymentDate = "2026-12-10" });
        Assert.That(updated.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That((await client.GetFromJsonAsync<JsonElement>(url)).GetProperty("serviceName").GetString(),
            Is.EqualTo("Video"));
        Assert.That((await client.PatchAsJsonAsync(url + "/status", new { isActive = false })).StatusCode,
            Is.EqualTo(HttpStatusCode.OK));
        Assert.That((await client.GetFromJsonAsync<JsonElement>("/api/analytics/expenses"))
            .GetProperty("yearlyExpenses").GetDecimal(), Is.Zero);
        Assert.That((await client.DeleteAsync(url)).StatusCode, Is.EqualTo(HttpStatusCode.NoContent));
        Assert.That((await client.GetAsync(url)).StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
    }

    [TestCase(0.0)]
    [TestCase(-1.0)]
    [TestCase(1.001)]
    public async Task InvalidPaymentDoesNotEnterHistory(double amount)
    {
        await SignIn("owner@example.com");
        var id = await CreateSubscription();
        var response = await client.PostAsJsonAsync("/api/payments", new { subscriptionId = id, amount });
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        Assert.That((await client.GetFromJsonAsync<JsonElement>("/api/payments/history")).GetArrayLength(),
            Is.Zero);
    }

    [TestCase(0.0, HttpStatusCode.BadRequest)]
    [TestCase(0.01, HttpStatusCode.Created)]
    [TestCase(1.001, HttpStatusCode.BadRequest)]
    [TestCase(999999999.99, HttpStatusCode.Created)]
    [TestCase(1000000000.0, HttpStatusCode.BadRequest)]
    public async Task SubscriptionPriceUsesInclusiveLimits(double price, HttpStatusCode expected)
    {
        await SignIn("owner@example.com");
        var response = await client.PostAsJsonAsync("/api/subscriptions",
            new { serviceName = "Music", price, nextPaymentDate = "2026-12-09" });
        Assert.That(response.StatusCode, Is.EqualTo(expected));
    }

    [Test]
    public async Task LoginRejectsUnknownEmail()
    {
        var response = await client.PostAsJsonAsync("/api/auth/login",
            new { email = "unknown@example.com", password = Password });
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
    }

    [Test]
    public async Task LoginIssuesTokenWithTwoHourLifetime()
    {
        var beforeLogin = DateTime.UtcNow;
        await SignIn("owner@example.com");
        var afterLogin = DateTime.UtcNow;
        var token = new JwtSecurityTokenHandler()
            .ReadJwtToken(client.DefaultRequestHeaders.Authorization!.Parameter!);

        Assert.That(token.ValidTo, Is.InRange(beforeLogin.AddHours(2).AddSeconds(-1),
            afterLogin.AddHours(2)));
    }

    [Test]
    public async Task ProtectedEndpointRejectsExpiredToken()
    {
        await SignIn("owner@example.com");
        Assert.That((await client.GetAsync("/api/subscriptions")).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        var handler = new JwtSecurityTokenHandler();
        var current = handler.ReadJwtToken(client.DefaultRequestHeaders.Authorization!.Parameter!);
        var credentials = new SigningCredentials(
            new SymmetricSecurityKey(Encoding.UTF8.GetBytes(factory.JwtKey)),
            SecurityAlgorithms.HmacSha256);
        var expired = new JwtSecurityToken(
            issuer: current.Issuer,
            audience: current.Audiences.Single(),
            claims: current.Claims.Where(claim => claim.Type != JwtRegisteredClaimNames.Exp),
            expires: DateTime.UtcNow.AddSeconds(-30),
            signingCredentials: credentials);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", handler.WriteToken(expired));

        Assert.That((await client.GetAsync("/api/subscriptions")).StatusCode,
            Is.EqualTo(HttpStatusCode.Unauthorized));
    }

    private async Task SignIn(string email)
    {
        var credentials = new { email, password = Password };
        var registration = await client.PostAsJsonAsync("/api/auth/register", credentials);
        Assert.That(registration.StatusCode, Is.EqualTo(HttpStatusCode.Created));

        var login = await client.PostAsJsonAsync("/api/auth/login", credentials);
        Assert.That(login.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        var body = await login.Content.ReadFromJsonAsync<JsonElement>();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", body.GetProperty("token").GetString());
    }

    private async Task<Guid> CreateSubscription()
    {
        var created = await client.PostAsJsonAsync("/api/subscriptions",
            new { serviceName = "Music", price = 300, nextPaymentDate = "2026-12-09" });
        Assert.That(created.StatusCode, Is.EqualTo(HttpStatusCode.Created));
        return (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private sealed class ApiFactory : WebApplicationFactory<Program>
    {
        private readonly string database = Path.Combine(Path.GetTempPath(), $"lab4-{Guid.NewGuid():N}.sqlite");
        public string JwtKey { get; } = Convert.ToBase64String(RandomNumberGenerator.GetBytes(48));

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseSetting("Jwt:Key", JwtKey);
            builder.UseSetting("ConnectionStrings:DefaultConnection",
                new SqliteConnectionStringBuilder { DataSource = database, Pooling = false }.ToString());
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing)
                File.Delete(database);
        }
    }
}
