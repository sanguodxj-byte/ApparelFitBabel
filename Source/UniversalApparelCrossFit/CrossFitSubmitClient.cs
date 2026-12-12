using System;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Verse;

namespace UniversalApparelCrossFit
{
    public sealed class SubmitResult
    {
        public bool Success;
        public string Message;
        public string IssueUrl;
        public int IssueNumber;
    }

    /// <summary>
    /// Asynchronous HTTP client that submits player-tuned parameter patches to the configured
    /// Cloudflare Worker relay endpoint, which validates the payload and opens a GitHub Issue
    /// without ever exposing any GitHub Token in the client mod.
    /// </summary>
    public static class CrossFitSubmitClient
    {
        private static readonly HttpClient Client = new()
        {
            Timeout = TimeSpan.FromSeconds(18)
        };

        public static string ConfiguredEndpoint { get; private set; } = string.Empty;

        public static bool IsEndpointConfigured =>
            !string.IsNullOrWhiteSpace(ConfiguredEndpoint)
            && ConfiguredEndpoint.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
            && !ConfiguredEndpoint.Contains("YOUR-SUBDOMAIN", StringComparison.OrdinalIgnoreCase);

        public static void LoadConfig(string modRootDir)
        {
            ConfiguredEndpoint = string.Empty;
            if (string.IsNullOrEmpty(modRootDir)) return;

            string cfgPath = Path.Combine(modRootDir, "Common", "CrossFitProfiles", "submit_config.json");
            if (!File.Exists(cfgPath)) return;

            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(cfgPath));
                if (doc.RootElement.TryGetProperty("workerEndpoint", out var el) && el.ValueKind == JsonValueKind.String)
                {
                    ConfiguredEndpoint = (el.GetString() ?? string.Empty).Trim();
                }
            }
            catch (Exception ex)
            {
                Log.Warning($"[UniversalApparelCrossFit] Failed to read submit_config.json: {ex.Message}");
            }
        }

        public static Task<SubmitResult> SubmitAsync(string payloadJson, string endpointOverride = null)
        {
            string url = !string.IsNullOrWhiteSpace(endpointOverride)
                ? endpointOverride.Trim()
                : ConfiguredEndpoint;

            if (string.IsNullOrWhiteSpace(url)
                || !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                || url.Contains("YOUR-SUBDOMAIN", StringComparison.OrdinalIgnoreCase))
            {
                return Task.FromResult(new SubmitResult
                {
                    Success = false,
                    Message = "ENDPOINT_NOT_CONFIGURED"
                });
            }

            return Task.Run(async () =>
            {
                try
                {
                    using var req = new HttpRequestMessage(HttpMethod.Post, url)
                    {
                        Content = new StringContent(payloadJson, Encoding.UTF8, "application/json")
                    };
                    req.Headers.TryAddWithoutValidation("User-Agent", "UniversalApparelCrossFit-RimWorld/1.7");

                    using HttpResponseMessage resp = await Client.SendAsync(req).ConfigureAwait(false);
                    string body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);

                    if (resp.IsSuccessStatusCode)
                    {
                        string issueUrl = string.Empty;
                        int issueNumber = 0;
                        try
                        {
                            using var doc = JsonDocument.Parse(body);
                            var root = doc.RootElement;
                            if (root.TryGetProperty("issueUrl", out var uEl) && uEl.ValueKind == JsonValueKind.String)
                                issueUrl = uEl.GetString() ?? string.Empty;
                            if (root.TryGetProperty("issueNumber", out var nEl) && nEl.ValueKind == JsonValueKind.Number)
                                issueNumber = nEl.GetInt32();
                        }
                        catch { }

                        return new SubmitResult
                        {
                            Success = true,
                            IssueUrl = issueUrl,
                            IssueNumber = issueNumber,
                            Message = issueNumber > 0 ? $"#{issueNumber}" : "OK"
                        };
                    }

                    string errDetail = $"HTTP {(int)resp.StatusCode}";
                    try
                    {
                        using var doc = JsonDocument.Parse(body);
                        if (doc.RootElement.TryGetProperty("error", out var eEl) && eEl.ValueKind == JsonValueKind.String)
                        {
                            errDetail = $"{errDetail}: {eEl.GetString()}";
                        }
                    }
                    catch { }

                    return new SubmitResult
                    {
                        Success = false,
                        Message = errDetail
                    };
                }
                catch (TaskCanceledException)
                {
                    return new SubmitResult
                    {
                        Success = false,
                        Message = "Request timed out"
                    };
                }
                catch (Exception ex)
                {
                    return new SubmitResult
                    {
                        Success = false,
                        Message = ex.Message
                    };
                }
            });
        }
    }
}
