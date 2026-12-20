using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace WebIqMovieChat.Tests;

public sealed class ConfigAndSessionTests
{
    [Fact]
    public void DefaultsBudgetAndOnlyAllowsAzureEndpointAfterReplacingPlaceholder()
    {
        var config = TestData.Config();
        Assert.Equal(8, config.Planning.MaxTotalQueries);
        Assert.Equal("movies.openai.azure.com", config.ValidateOpenAi().Host);
        var placeholder = TestData.Config(s => s["AzureOpenAI:Endpoint"] = "https://<your-resource>.openai.azure.com/");
        Assert.Contains("AzureOpenAI:Endpoint placeholder", Assert.Throws<ConfigurationException>(() => placeholder.ValidateOpenAi()).Message);
    }

    [Fact]
    public void BlankSettingNamesTheKeyAndUserSecrets()
    {
        var error = Assert.Throws<ConfigurationException>(() => TestData.Config(s => s["AzureOpenAI:Deployment"] = " "));
        Assert.Contains("AzureOpenAI:Deployment", error.Message);
        Assert.Contains("user-secrets", error.Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("0")]
    [InlineData("41")]
    [InlineData("2.5")]
    [InlineData("eight")]
    public void RejectsInvalidTotalBudget(string value)
    {
        var error = Assert.Throws<ConfigurationException>(() => TestData.Config(s => s["QueryPlanning:MaxTotalQueries"] = value));
        Assert.Contains("QueryPlanning:MaxTotalQueries", error.Message);
    }

    [Theory]
    [InlineData("AZURE_TENANT_ID")]
    [InlineData("AZURE_CLIENT_ID")]
    [InlineData("AZURE_CLIENT_CERTIFICATE_PATH")]
    public void CertificateAuthRequiresExplicitIdentity(string absent)
    {
        var error = Assert.Throws<ConfigurationException>(() => new WebIqAuth(key => key == absent ? " " : "configured"));
        Assert.Contains(absent, error.Message);
    }

    [Theory]
    [InlineData(false, null)]
    [InlineData(false, "")]
    [InlineData(true, "test password with spaces ")]
    public void CertificateAuthLoadsPemWithItsPrivateKey(bool encrypted, string? configuredPassword)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=Movie Chat test", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddDays(1));
        var path = Path.GetTempFileName();
        try
        {
            var privateKey = encrypted
                ? key.ExportEncryptedPkcs8PrivateKeyPem(configuredPassword!, new PbeParameters(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA256, 2000))
                : key.ExportPkcs8PrivateKeyPem();
            File.WriteAllText(path, certificate.ExportCertificatePem() + "\n" + privateKey);
            using var provider = new WebIqAuth(name => name switch
            {
                "AZURE_TENANT_ID" or "AZURE_CLIENT_ID" => Guid.NewGuid().ToString(),
                "AZURE_CLIENT_CERTIFICATE_PATH" => path,
                "AZURE_CLIENT_CERTIFICATE_PASSWORD" => configuredPassword,
                _ => null
            });
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void SessionsBoundHistoryAndIgnoreStaleUpdatesAfterDeleteOrExpiration()
    {
        var clock = new TestData.FakeTime();
        using var store = new SessionStore(new(3000, 5, 2), clock);
        var original = store.GetOrCreate(Guid.Empty);
        Assert.Same(original, store.GetOrCreate(original.Id));
        store.Update(original, [new("user", "old"), new("user", "recent"), new("assistant", "answer")], new());
        Assert.Equal(new[] { "recent", "answer" }, store.Snapshot(original).History.Select(message => message.Content));

        clock.Now += TimeSpan.FromMinutes(6);
        store.Update(original, [new("user", "expired write")], new());
        Assert.Equal(2, store.Snapshot(original).History.Count);
        var next = store.GetOrCreate(original.Id);
        Assert.NotEqual(original.Id, next.Id);
        store.Delete(next.Id);
        store.Update(next, [new("user", "deleted write")], new());
        Assert.Empty(store.Snapshot(next).History);
        Assert.NotEqual(next.Id, store.GetOrCreate(next.Id).Id);
    }

    [Fact]
    public void AcceptsNewSessionsWhenCacheReachesCapacity()
    {
        using var store = new SessionStore(new(3000, 5, 2), new TestData.FakeTime());
        for (var index = 0; index < 1024; index++)
            store.GetOrCreate(Guid.Empty);
        var latest = store.GetOrCreate(Guid.Empty);
        Assert.Same(latest, store.GetOrCreate(latest.Id));
    }

    [Fact]
    public async Task TurnWaitingIsCancelableAndDoesNotBlockAnotherSession()
    {
        using var store = new SessionStore(new(3000, 5, 2), TimeProvider.System);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var held = await store.BeginTurnAsync(Guid.Empty, deadline.Token);
        using var waiting = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
        var next = store.BeginTurnAsync(held.Session.Id, waiting.Token);
        Assert.False(next.IsCompleted);
        using var other = await store.BeginTurnAsync(Guid.Empty, deadline.Token);
        Assert.NotEqual(held.Session.Id, other.Session.Id);
        await waiting.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => next);
    }

    [Fact]
    public async Task QueuedTurnStartsFreshAfterSessionDeletion()
    {
        using var store = new SessionStore(new(3000, 5, 2), TimeProvider.System);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var held = await store.BeginTurnAsync(Guid.Empty, deadline.Token);
        store.Update(held.Session, [new("user", "Previous turn")], new());
        var queued = store.BeginTurnAsync(held.Session.Id, deadline.Token);
        Assert.False(queued.IsCompleted);
        store.Delete(held.Session.Id);
        held.Dispose();

        using var fresh = await queued;
        Assert.NotEqual(held.Session.Id, fresh.Session.Id);
        Assert.Empty(store.Snapshot(fresh.Session).History);
    }
}
