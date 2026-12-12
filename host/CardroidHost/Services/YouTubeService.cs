using System.Collections.Concurrent;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CardroidHost.Protocol;

namespace CardroidHost.Services;

/// <summary>
/// Live YouTube & YouTube Music search via public InnerTube API (zero API key required),
/// plus Bluetooth-friendly JPEG thumbnail compression (160px, ~4-6 KB) with in-memory cache.
/// </summary>
public sealed class YouTubeService : IDisposable
{
    private readonly HttpClient _http = new()
    {
        Timeout = TimeSpan.FromSeconds(12)
    };

    private readonly ConcurrentDictionary<string, string> _thumbUrlMap = new();
    private readonly ConcurrentDictionary<string, string> _compressedThumbCache = new();

    public YouTubeService()
    {
        _http.DefaultRequestHeaders.UserAgent.ParseAdd(
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");
        _http.DefaultRequestHeaders.AcceptLanguage.ParseAdd("pt-BR,pt;q=0.9,en;q=0.8");
    }

    public static string MakeThumbKey(string videoId) => $"yt_{videoId}";

    public void RegisterThumbUrl(string key, string url)
    {
        if (!string.IsNullOrWhiteSpace(key) && !string.IsNullOrWhiteSpace(url))
            _thumbUrlMap[key] = url;
    }

    public async Task<List<SearchResultItem>> SearchAsync(string query, string source = "ytmusic")
    {
        var results = new List<SearchResultItem>();
        if (string.IsNullOrWhiteSpace(query)) return results;

        try
        {
            // Use YouTube InnerTube WEB search — for ytmusic, add music bias if helpful, or query music endpoint with fallback
            string searchQuery = source == "ytmusic" && !query.Contains("audio", StringComparison.OrdinalIgnoreCase)
                ? query
                : query;

            var bodyObj = new
            {
                context = new
                {
                    client = new
                    {
                        clientName = "WEB",
                        clientVersion = "2.20250101.00.00",
                        hl = "pt",
                        gl = "BR"
                    }
                },
                query = searchQuery
            };

            using var content = new StringContent(JsonSerializer.Serialize(bodyObj), Encoding.UTF8, "application/json");
            using var resp = await _http.PostAsync("https://www.youtube.com/youtubei/v1/search?prettyPrint=false", content);
            resp.EnsureSuccessStatusCode();

            var json = await resp.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(json);

            ExtractVideoRenderers(doc.RootElement, source, results, maxItems: 14);
        }
        catch
        {
            // Offline or transient network error — return empty list cleanly
        }

        return results;
    }

    private void ExtractVideoRenderers(JsonElement el, string source, List<SearchResultItem> output, int maxItems)
    {
        if (output.Count >= maxItems) return;

        if (el.ValueKind == JsonValueKind.Object)
        {
            if (el.TryGetProperty("videoRenderer", out var vr) && vr.ValueKind == JsonValueKind.Object)
            {
                var videoId = vr.TryGetProperty("videoId", out var vidEl) ? vidEl.GetString() : null;
                if (!string.IsNullOrWhiteSpace(videoId) && output.All(x => x.VideoId != videoId))
                {
                    var title = ReadRunsOrSimple(vr, "title");
                    var artist = ReadRunsOrSimple(vr, "ownerText");
                    if (string.IsNullOrWhiteSpace(artist))
                        artist = ReadRunsOrSimple(vr, "longBylineText");
                    var duration = ReadRunsOrSimple(vr, "lengthText");

                    if (!string.IsNullOrWhiteSpace(title))
                    {
                        var thumbUrl = $"https://i.ytimg.com/vi/{videoId}/mqdefault.jpg";
                        var key = MakeThumbKey(videoId);
                        RegisterThumbUrl(key, thumbUrl);

                        output.Add(new SearchResultItem
                        {
                            VideoId = videoId,
                            Title = title,
                            Artist = string.IsNullOrWhiteSpace(artist) ? "YouTube" : artist,
                            Duration = duration,
                            Source = source == "youtube" ? "youtube" : "ytmusic",
                            ThumbKey = key,
                            ThumbUrl = thumbUrl
                        });
                    }
                }
                return;
            }

            foreach (var prop in el.EnumerateObject())
            {
                ExtractVideoRenderers(prop.Value, source, output, maxItems);
                if (output.Count >= maxItems) return;
            }
        }
        else if (el.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in el.EnumerateArray())
            {
                ExtractVideoRenderers(item, source, output, maxItems);
                if (output.Count >= maxItems) return;
            }
        }
    }

    private static string ReadRunsOrSimple(JsonElement parent, string propName)
    {
        if (!parent.TryGetProperty(propName, out var el)) return "";
        if (el.TryGetProperty("simpleText", out var st))
            return st.GetString() ?? "";
        if (el.TryGetProperty("runs", out var runs) && runs.ValueKind == JsonValueKind.Array)
        {
            var sb = new StringBuilder();
            foreach (var r in runs.EnumerateArray())
            {
                if (r.TryGetProperty("text", out var t))
                    sb.Append(t.GetString());
            }
            return sb.ToString();
        }
        return "";
    }

    /// <summary>
    /// Fetches and compresses any remote thumbnail or local game cover to a tiny ~4-6 KB JPEG
    /// suitable for ultra-fast Bluetooth RFCOMM transfer without interfering with A2DP audio.
    /// </summary>
    public async Task<string?> GetCompressedThumbBase64Async(string key, string? explicitUrl = null, string? localFilePath = null)
    {
        if (_compressedThumbCache.TryGetValue(key, out var cached))
            return cached;

        try
        {
            byte[]? rawBytes = null;
            if (!string.IsNullOrWhiteSpace(localFilePath) && File.Exists(localFilePath))
            {
                rawBytes = await File.ReadAllBytesAsync(localFilePath);
            }
            else
            {
                var url = explicitUrl;
                if (string.IsNullOrWhiteSpace(url))
                    _thumbUrlMap.TryGetValue(key, out url);
                if (string.IsNullOrWhiteSpace(url) && key.StartsWith("yt_"))
                    url = $"https://i.ytimg.com/vi/{key[3..]}/mqdefault.jpg";

                if (!string.IsNullOrWhiteSpace(url))
                    rawBytes = await _http.GetByteArrayAsync(url);
            }

            if (rawBytes == null || rawBytes.Length == 0) return null;

            using var inMs = new MemoryStream(rawBytes);
            using var srcImg = Image.FromStream(inMs);
            int targetW = 160;
            int targetH = Math.Max(90, (int)Math.Round(srcImg.Height * (targetW / (double)srcImg.Width)));
            if (targetH > 160)
            {
                targetH = 160;
                targetW = Math.Max(90, (int)Math.Round(srcImg.Width * (targetH / (double)srcImg.Height)));
            }

            using var bmp = new Bitmap(targetW, targetH);
            using (var g = Graphics.FromImage(bmp))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.SmoothingMode = SmoothingMode.HighQuality;
                g.DrawImage(srcImg, 0, 0, targetW, targetH);
            }

            using var outMs = new MemoryStream();
            var jpegEncoder = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);
            using var encParams = new EncoderParameters(1);
            encParams.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 62L);
            bmp.Save(outMs, jpegEncoder, encParams);

            var b64 = Convert.ToBase64String(outMs.ToArray());
            if (_compressedThumbCache.Count > 200) _compressedThumbCache.Clear();
            _compressedThumbCache[key] = b64;
            return b64;
        }
        catch
        {
            return null;
        }
    }

    public static string HashKey(string input)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexString(hash)[..12].ToLowerInvariant();
    }

    public void Dispose() => _http.Dispose();
}
