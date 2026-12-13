using System;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using Verse;

namespace ApparelFitBabel
{
    public sealed class CloudSyncResult
    {
        public bool Success;
        public string Message;
        public int RaceCount;
        public int RuleCount;
    }

    /// <summary>
    /// Manual user-triggered downloader that pulls the latest CI-merged Babel community database
    /// (race_profiles.json, fit_rules.json, tuning_overrides.json) from GitHub into
    /// Config/ApparelFitBabel/CommunityCache/ and hot-reloads meshes in-game without waiting for a Workshop build.
    /// Never performs silent background networking.
    /// </summary>
    public static class CommunityDbSyncClient
    {
        private const string DefaultRawBaseUrl = "https://raw.githubusercontent.com/sanguodxj-byte/ApparelFitBabel/main/Common/CrossFitProfiles";

        private static readonly HttpClient Client = new()
        {
            Timeout = TimeSpan.FromSeconds(22)
        };

        public static string ConfiguredBaseUrl { get; private set; } = DefaultRawBaseUrl;

        public static void LoadConfig(string modRootDir)
        {
            ConfiguredBaseUrl = DefaultRawBaseUrl;
            if (string.IsNullOrEmpty(modRootDir)) return;

            string cfgPath = Path.Combine(modRootDir, "Common", "CrossFitProfiles", "submit_config.json");
            if (!File.Exists(cfgPath)) return;

            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(cfgPath));
                if (doc.RootElement.TryGetProperty("communityDbBaseUrl", out var el) && el.ValueKind == JsonValueKind.String)
                {
                    string custom = (el.GetString() ?? "").Trim().TrimEnd('/');
                    if (custom.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                        ConfiguredBaseUrl = custom;
                }
            }
            catch { }
        }

        public static Task<CloudSyncResult> DownloadLatestAsync()
        {
            string baseUrl = ConfiguredBaseUrl;
            string cacheDir = ProfileDatabase.TryGetConfigSubDir("CommunityCache");
            if (string.IsNullOrEmpty(cacheDir))
            {
                return Task.FromResult(new CloudSyncResult
                {
                    Success = false,
                    Message = "Config directory unavailable"
                });
            }

            return Task.Run(async () =>
            {
                try
                {
                    string racesJson = await FetchValidatedJsonAsync($"{baseUrl}/race_profiles.json", "races").ConfigureAwait(false);
                    string rulesJson = await FetchValidatedJsonAsync($"{baseUrl}/fit_rules.json", "garments").ConfigureAwait(false);
                    string tuningsJson = await FetchValidatedJsonAsync($"{baseUrl}/tuning_overrides.json", "schemaVersion").ConfigureAwait(false);

                    Directory.CreateDirectory(cacheDir);
                    WriteAtomic(Path.Combine(cacheDir, "race_profiles.json"), racesJson);
                    WriteAtomic(Path.Combine(cacheDir, "fit_rules.json"), rulesJson);
                    WriteAtomic(Path.Combine(cacheDir, "tuning_overrides.json"), tuningsJson);

                    int raceCount = 0;
                    int ruleCount = 0;
                    using (var rDoc = JsonDocument.Parse(racesJson))
                    {
                        if (rDoc.RootElement.TryGetProperty("races", out var rEl) && rEl.ValueKind == JsonValueKind.Object)
                            foreach (var _ in rEl.EnumerateObject()) raceCount++;
                    }
                    using (var fDoc = JsonDocument.Parse(rulesJson))
                    {
                        if (fDoc.RootElement.TryGetProperty("garments", out var gEl) && gEl.ValueKind == JsonValueKind.Object)
                            foreach (var _ in gEl.EnumerateObject()) ruleCount++;
                    }

                    return new CloudSyncResult
                    {
                        Success = true,
                        RaceCount = raceCount,
                        RuleCount = ruleCount,
                        Message = "OK"
                    };
                }
                catch (TaskCanceledException)
                {
                    return new CloudSyncResult
                    {
                        Success = false,
                        Message = "Connection timed out"
                    };
                }
                catch (Exception ex)
                {
                    return new CloudSyncResult
                    {
                        Success = false,
                        Message = ex.Message
                    };
                }
            });
        }

        private static async Task<string> FetchValidatedJsonAsync(string url, string requiredProp)
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.TryAddWithoutValidation("User-Agent", "ApparelFitBabel-RimWorld/1.7");
            using HttpResponseMessage resp = await Client.SendAsync(req).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
                throw new IOException($"HTTP {(int)resp.StatusCode} ({Path.GetFileName(url)})");

            string text = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty(requiredProp, out _))
                throw new InvalidDataException($"Invalid schema in {Path.GetFileName(url)}");

            return text;
        }

        private static void WriteAtomic(string path, string content)
        {
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, content);
            File.Copy(tmp, path, overwrite: true);
        }
    }
}
