// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

namespace WebIqVendorQuestionnaire.Tests;

public sealed class SettingsTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory().FullName;
    private string AppSettings => Path.Combine(_folder, "appsettings.json");
    private string Secrets => Path.Combine(_folder, "secrets.json");

    [Fact]
    public void LaterSourcesWinAppSettingsThenSecretsThenEnvironment()
    {
        File.WriteAllText(AppSettings, """{"WEBIQ_API_KEY":"from-appsettings"}""");
        Assert.Equal("from-appsettings", Key(environment: []));

        File.WriteAllText(Secrets, """{"WEBIQ_API_KEY":"from-secrets"}""");
        Assert.Equal("from-secrets", Key(environment: []));
        Assert.Equal("from-environment", Key(environment: [new("WEBIQ_API_KEY", "from-environment")]));
    }

    [Fact]
    public void BlankEnvironmentVariableOverridesSecretSoTheKeyIsReportedMissing()
    {
        File.WriteAllText(Secrets, """{"WEBIQ_API_KEY":"from-secrets"}""");
        Assert.Equal("", Key(environment: [new("WEBIQ_API_KEY", "")]));
    }

    [Fact]
    public void MissingFilesAreOptional()
    {
        Assert.Null(Key(environment: []));
    }

    [Theory]
    [InlineData("appsettings.json")]
    [InlineData("secrets.json")]
    public void MalformedJsonHasAFriendlyError(string file)
    {
        File.WriteAllText(Path.Combine(_folder, file), "{");
        var error = Assert.Throws<ArgumentException>(() => Key(environment: []));
        Assert.Contains("valid JSON", error.Message);
    }

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string? Key(KeyValuePair<string, string?>[] environment) =>
        Settings.Build(AppSettings, Secrets, environment)[Settings.ApiKeyName];
}
