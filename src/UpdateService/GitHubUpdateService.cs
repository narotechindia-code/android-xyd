using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using AndroidXYD.SharedContracts;
using AndroidXYD.SharedContracts.Services;
using Microsoft.Extensions.Logging;

namespace AndroidXYD.UpdateService;

public sealed class GitHubUpdateService : IUpdateService
{
    private static readonly HttpClient HttpClient = CreateHttpClient();
    private readonly ILogger<GitHubUpdateService> _logger;

    public GitHubUpdateService(ILogger<GitHubUpdateService> logger)
    {
        _logger = logger;
    }

    public async Task<string?> CheckLatestStableVersionAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var url = $"https://api.github.com/repos/{ProductConstants.GitHubOwner}/{ProductConstants.GitHubRepository}/releases/latest";
            using var response = await HttpClient.GetAsync(url, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                _logger.LogInformation("GitHub release check returned HTTP {StatusCode}", (int)response.StatusCode);
                return null;
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
            if (doc.RootElement.TryGetProperty("prerelease", out var pre) && pre.GetBoolean())
            {
                return null;
            }

            if (doc.RootElement.TryGetProperty("tag_name", out var tag))
            {
                var version = tag.GetString()?.TrimStart('v', 'V');
                return IsNewerVersion(version, ProductConstants.AppVersion) ? version : null;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Failed to check GitHub Releases for Android XYD updates.");
        }

        return null;
    }

    public static bool IsNewerVersion(string? candidate, string current)
    {
        if (string.IsNullOrWhiteSpace(candidate)) return false;
        return Version.TryParse(candidate, out var candVer) &&
               Version.TryParse(current, out var currVer) &&
               candVer > currVer;
    }

    public static async Task<bool> VerifyFileSha256Async(string filePath, string expectedSha256, CancellationToken cancellationToken = default)
    {
        await using var stream = File.OpenRead(filePath);
        var hash = await SHA256.HashDataAsync(stream, cancellationToken);
        var actual = Convert.ToHexString(hash);
        return actual.Equals(expectedSha256.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"{ProductConstants.ApplicationIdentifier}/{ProductConstants.AppVersion}");
        return client;
    }
}
