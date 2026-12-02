using System;
using System.IO;
using System.Text.Json;

namespace ExamPro.WinForms;

/// <summary>
/// Client settings. Read from appsettings.json next to the executable; the
/// EXAMPRO_API_URL environment variable overrides the server address.
/// </summary>
public sealed class AppConfig
{
    public const string DefaultApiBaseUrl = "http://localhost:5000/";

    public string ApiBaseUrl { get; init; } = DefaultApiBaseUrl;
    public int RequestTimeoutSeconds { get; init; } = 30;

    public static AppConfig Current { get; } = Load();

    private static AppConfig Load()
    {
        var config = new AppConfig();
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, "appsettings.json");
            if (File.Exists(path))
            {
                config = JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(path),
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true, ReadCommentHandling = JsonCommentHandling.Skip })
                    ?? config;
            }
        }
        catch (Exception)
        {
            // A broken settings file must not stop an exam: fall back to defaults.
        }

        var overrideUrl = Environment.GetEnvironmentVariable("EXAMPRO_API_URL");
        var url = string.IsNullOrWhiteSpace(overrideUrl) ? config.ApiBaseUrl : overrideUrl;

        return new AppConfig
        {
            ApiBaseUrl = NormalizeUrl(url),
            RequestTimeoutSeconds = Math.Clamp(config.RequestTimeoutSeconds, 5, 300)
        };
    }

    public static string NormalizeUrl(string? url)
    {
        var value = string.IsNullOrWhiteSpace(url) ? DefaultApiBaseUrl : url.Trim();
        if (!Uri.TryCreate(value, UriKind.Absolute, out _)) value = DefaultApiBaseUrl;
        return value.EndsWith('/') ? value : value + "/";
    }
}
