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
/// Separate YouTube Music (WEB_REMIX) and YouTube Video (WEB) search + live Up-Next suggestions
/// via public InnerTube APIs (zero API key required), plus Bluetooth-friendly JPEG thumbnail compression.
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

        if (source == "ytmusic")
        {
            await SearchYouTubeMusicAsync(query, results, maxItems: 14);
            // Fallback to general YouTube search if music endpoint returned sparse results (e.g. niche karaoke)
            if (results.Count < 4)
            {
                await SearchYouTubeWebAsync(query, "ytmusic", results, maxItems: 14);
            }
            return results;
        }

        await SearchYouTubeWebAsync(query, "youtube", results, maxItems: 14);
        return results;
    }

    private async Task SearchYouTubeMusicAsync(string query, List<SearchResultItem> output, int maxItems)
    {
        try
        {
            var bodyObj = new
            {
                context = new
                {
                    client = new
                    {
                        clientName = "WEB_REMIX",
                        clientVersion = "1.20250101.01.00",
                        hl = "pt",
                        gl = "BR"
                    }
                },
                query
            };

            using var req = new HttpRequestMessage(HttpMethod.Post, "https://music.youtube.com/youtubei/v1/search?prettyPrint=false")
            {
                Content = new StringContent(JsonSerializer.Serialize(bodyObj), Encoding.UTF8, "application/json")
            };
            req.Headers.TryAddWithoutValidation("Origin", "https://music.youtube.com");

            using var resp = await _http.SendAsync(req);
            resp.EnsureSuccessStatusCode();

            var json = await resp.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(json);
            ExtractMusicResponsiveItems(doc.RootElement, output, maxItems);
        }
        catch { }
    }

    private async Task SearchYouTubeWebAsync(string query, string sourceTag, List<SearchResultItem> output, int maxItems)
    {
        try
        {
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
                query
            };

            using var content = new StringContent(JsonSerializer.Serialize(bodyObj), Encoding.UTF8, "application/json");
            using var resp = await _http.PostAsync("https://www.youtube.com/youtubei/v1/search?prettyPrint=false", content);
            resp.EnsureSuccessStatusCode();

            var json = await resp.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(json);
            ExtractVideoRenderers(doc.RootElement, sourceTag, output, maxItems);
        }
        catch { }
    }

    /// <summary>
    /// Fetches real personalized "Up Next / Related" suggestions directly from YouTube Music
    /// or YouTube Video InnerTube /next endpoints based on the currently playing videoId!
    /// </summary>
    public async Task<List<SearchResultItem>> GetSuggestionsAsync(string videoId, string source = "ytmusic", HashSet<string>? excludeIds = null)
    {
        var results = new List<SearchResultItem>();
        if (string.IsNullOrWhiteSpace(videoId)) return results;

        excludeIds ??= [];
        excludeIds.Add(videoId);

        if (source == "ytmusic")
        {
            try
            {
                var bodyObj = new
                {
                    context = new
                    {
                        client = new
                        {
                            clientName = "WEB_REMIX",
                            clientVersion = "1.20250101.01.00",
                            hl = "pt",
                            gl = "BR"
                        }
                    },
                    videoId,
                    playlistId = $"RDAMVM{videoId}"
                };

                using var req = new HttpRequestMessage(HttpMethod.Post, "https://music.youtube.com/youtubei/v1/next?prettyPrint=false")
                {
                    Content = new StringContent(JsonSerializer.Serialize(bodyObj), Encoding.UTF8, "application/json")
                };
                req.Headers.TryAddWithoutValidation("Origin", "https://music.youtube.com");

                using var resp = await _http.SendAsync(req);
                resp.EnsureSuccessStatusCode();

                var json = await resp.Content.ReadAsStringAsync();
                using var doc = JsonDocument.Parse(json);
                ExtractPlaylistPanelItems(doc.RootElement, "ytmusic", excludeIds, results, maxItems: 12);
            }
            catch { }
        }
        else
        {
            try
            {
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
                    videoId
                };

                using var content = new StringContent(JsonSerializer.Serialize(bodyObj), Encoding.UTF8, "application/json");
                using var resp = await _http.PostAsync("https://www.youtube.com/youtubei/v1/next?prettyPrint=false", content);
                resp.EnsureSuccessStatusCode();

                var json = await resp.Content.ReadAsStringAsync();
                using var doc = JsonDocument.Parse(json);
                ExtractEndScreenAndLockupVideos(doc.RootElement, "youtube", excludeIds, results, maxItems: 12);
            }
            catch { }
        }

        return results;
    }

    private void ExtractMusicResponsiveItems(JsonElement el, List<SearchResultItem> output, int maxItems)
    {
        if (output.Count >= maxItems) return;

        if (el.ValueKind == JsonValueKind.Object)
        {
            if (el.TryGetProperty("musicResponsiveListItemRenderer", out var mr) && mr.ValueKind == JsonValueKind.Object)
            {
                var videoId = FindNestedVideoId(mr);
                if (!string.IsNullOrWhiteSpace(videoId) && output.All(x => x.VideoId != videoId))
                {
                    string title = "";
                    string artist = "";
                    string duration = "";

                    if (mr.TryGetProperty("flexColumns", out var cols) && cols.ValueKind == JsonValueKind.Array)
                    {
                        int colIdx = 0;
                        foreach (var col in cols.EnumerateArray())
                        {
                            var text = ReadMusicFlexColumn(col);
                            if (colIdx == 0)
                            {
                                title = text;
                            }
                            else if (colIdx == 1 && !string.IsNullOrWhiteSpace(text))
                            {
                                var parts = text.Split('•', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
                                foreach (var part in parts)
                                {
                                    if (part.Contains(':') && part.Length <= 8 && part.All(c => char.IsDigit(c) || c == ':'))
                                        duration = part;
                                    else if (string.IsNullOrEmpty(artist) &&
                                             !part.Equals("Música", StringComparison.OrdinalIgnoreCase) &&
                                             !part.Equals("Vídeo", StringComparison.OrdinalIgnoreCase) &&
                                             !part.Equals("Song", StringComparison.OrdinalIgnoreCase) &&
                                             !part.Equals("Video", StringComparison.OrdinalIgnoreCase))
                                        artist = part;
                                }
                            }
                            colIdx++;
                        }
                    }

                    if (!string.IsNullOrWhiteSpace(title))
                    {
                        var thumbUrl = ExtractBestThumbnail(mr) ?? $"https://i.ytimg.com/vi/{videoId}/mqdefault.jpg";
                        var key = MakeThumbKey(videoId);
                        RegisterThumbUrl(key, thumbUrl);
                        output.Add(new SearchResultItem
                        {
                            VideoId = videoId,
                            Title = title,
                            Artist = string.IsNullOrWhiteSpace(artist) ? "YouTube Music" : artist,
                            Duration = duration,
                            Source = "ytmusic",
                            ThumbKey = key,
                            ThumbUrl = thumbUrl
                        });
                    }
                }
                return;
            }

            foreach (var prop in el.EnumerateObject())
            {
                ExtractMusicResponsiveItems(prop.Value, output, maxItems);
                if (output.Count >= maxItems) return;
            }
        }
        else if (el.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in el.EnumerateArray())
            {
                ExtractMusicResponsiveItems(item, output, maxItems);
                if (output.Count >= maxItems) return;
            }
        }
    }

    private void ExtractPlaylistPanelItems(JsonElement el, string source, HashSet<string> excludeIds, List<SearchResultItem> output, int maxItems)
    {
        if (output.Count >= maxItems) return;

        if (el.ValueKind == JsonValueKind.Object)
        {
            if (el.TryGetProperty("playlistPanelVideoRenderer", out var pr) && pr.ValueKind == JsonValueKind.Object)
            {
                var videoId = pr.TryGetProperty("videoId", out var vidEl) ? vidEl.GetString() : null;
                if (!string.IsNullOrWhiteSpace(videoId) && !excludeIds.Contains(videoId) && output.All(x => x.VideoId != videoId))
                {
                    var title = ReadRunsOrSimple(pr, "title");
                    var artist = ReadRunsOrSimple(pr, "shortBylineText");
                    if (string.IsNullOrWhiteSpace(artist)) artist = ReadRunsOrSimple(pr, "longBylineText");
                    var duration = ReadRunsOrSimple(pr, "lengthText");

                    if (!string.IsNullOrWhiteSpace(title))
                    {
                        var thumbUrl = ExtractBestThumbnail(pr) ?? $"https://i.ytimg.com/vi/{videoId}/mqdefault.jpg";
                        var key = MakeThumbKey(videoId);
                        RegisterThumbUrl(key, thumbUrl);
                        output.Add(new SearchResultItem
                        {
                            VideoId = videoId,
                            Title = title,
                            Artist = string.IsNullOrWhiteSpace(artist) ? "YouTube Music" : artist,
                            Duration = duration,
                            Source = source,
                            ThumbKey = key,
                            ThumbUrl = thumbUrl
                        });
                    }
                }
                return;
            }

            foreach (var prop in el.EnumerateObject())
            {
                ExtractPlaylistPanelItems(prop.Value, source, excludeIds, output, maxItems);
                if (output.Count >= maxItems) return;
            }
        }
        else if (el.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in el.EnumerateArray())
            {
                ExtractPlaylistPanelItems(item, source, excludeIds, output, maxItems);
                if (output.Count >= maxItems) return;
            }
        }
    }

    private void ExtractEndScreenAndLockupVideos(JsonElement el, string source, HashSet<string> excludeIds, List<SearchResultItem> output, int maxItems)
    {
        if (output.Count >= maxItems) return;

        if (el.ValueKind == JsonValueKind.Object)
        {
            // 1. Classic YouTube End-Screen recommended videos
            if (el.TryGetProperty("endScreenVideoRenderer", out var es) && es.ValueKind == JsonValueKind.Object)
            {
                var videoId = es.TryGetProperty("videoId", out var vidEl) ? vidEl.GetString() : null;
                if (!string.IsNullOrWhiteSpace(videoId) && !excludeIds.Contains(videoId) && output.All(x => x.VideoId != videoId))
                {
                    var title = ReadRunsOrSimple(es, "title");
                    var artist = ReadRunsOrSimple(es, "shortBylineText");
                    var duration = ReadRunsOrSimple(es, "lengthText");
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
                            Source = source,
                            ThumbKey = key,
                            ThumbUrl = thumbUrl
                        });
                    }
                }
                return;
            }

            // 2. Modern YouTube 2025/2026 sidebar lockupViewModel videos
            if (el.TryGetProperty("lockupViewModel", out var lv) && lv.ValueKind == JsonValueKind.Object)
            {
                var cType = lv.TryGetProperty("contentType", out var ct) ? ct.GetString() : "";
                var videoId = lv.TryGetProperty("contentId", out var cid) ? cid.GetString() : null;
                if (cType == "LOCKUP_CONTENT_TYPE_VIDEO" &&
                    !string.IsNullOrWhiteSpace(videoId) &&
                    videoId.Length == 11 &&
                    !excludeIds.Contains(videoId) &&
                    output.All(x => x.VideoId != videoId))
                {
                    string title = "";
                    string artist = "";
                    if (lv.TryGetProperty("metadata", out var md) &&
                        md.TryGetProperty("lockupMetadataViewModel", out var lmd))
                    {
                        if (lmd.TryGetProperty("title", out var tEl) && tEl.TryGetProperty("content", out var tc))
                            title = tc.GetString() ?? "";
                        if (lmd.TryGetProperty("metadata", out var cmdWrap) &&
                            cmdWrap.TryGetProperty("contentMetadataViewModel", out var cmd) &&
                            cmd.TryGetProperty("metadataRows", out var rows) &&
                            rows.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var row in rows.EnumerateArray())
                            {
                                if (row.TryGetProperty("metadataParts", out var parts) && parts.ValueKind == JsonValueKind.Array)
                                {
                                    foreach (var part in parts.EnumerateArray())
                                    {
                                        if (part.TryGetProperty("text", out var pt) && pt.TryGetProperty("content", out var pc))
                                        {
                                            artist = pc.GetString() ?? "";
                                            break;
                                        }
                                    }
                                }
                                if (!string.IsNullOrWhiteSpace(artist)) break;
                            }
                        }
                    }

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
                            Duration = "",
                            Source = source,
                            ThumbKey = key,
                            ThumbUrl = thumbUrl
                        });
                    }
                }
                return;
            }

            foreach (var prop in el.EnumerateObject())
            {
                ExtractEndScreenAndLockupVideos(prop.Value, source, excludeIds, output, maxItems);
                if (output.Count >= maxItems) return;
            }
        }
        else if (el.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in el.EnumerateArray())
            {
                ExtractEndScreenAndLockupVideos(item, source, excludeIds, output, maxItems);
                if (output.Count >= maxItems) return;
            }
        }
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

    private static string? FindNestedVideoId(JsonElement el)
    {
        if (el.ValueKind == JsonValueKind.Object)
        {
            if (el.TryGetProperty("watchEndpoint", out var we) &&
                we.TryGetProperty("videoId", out var vid) &&
                vid.ValueKind == JsonValueKind.String)
            {
                var v = vid.GetString();
                if (!string.IsNullOrWhiteSpace(v)) return v;
            }
            foreach (var prop in el.EnumerateObject())
            {
                var found = FindNestedVideoId(prop.Value);
                if (found != null) return found;
            }
        }
        else if (el.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in el.EnumerateArray())
            {
                var found = FindNestedVideoId(item);
                if (found != null) return found;
            }
        }
        return null;
    }

    private static string ReadMusicFlexColumn(JsonElement col)
    {
        if (col.TryGetProperty("musicResponsiveListItemFlexColumnRenderer", out var r) &&
            r.TryGetProperty("text", out var t) &&
            t.TryGetProperty("runs", out var runs) &&
            runs.ValueKind == JsonValueKind.Array)
        {
            var sb = new StringBuilder();
            foreach (var run in runs.EnumerateArray())
            {
                if (run.TryGetProperty("text", out var txt)) sb.Append(txt.GetString());
            }
            return sb.ToString();
        }
        return "";
    }

    private static string? ExtractBestThumbnail(JsonElement parent)
    {
        try
        {
            JsonElement thumbs = default;
            if (parent.TryGetProperty("thumbnail", out var t1))
            {
                if (t1.TryGetProperty("thumbnails", out var arr1)) thumbs = arr1;
                else if (t1.TryGetProperty("musicThumbnailRenderer", out var mtr) &&
                         mtr.TryGetProperty("thumbnail", out var t2) &&
                         t2.TryGetProperty("thumbnails", out var arr2)) thumbs = arr2;
            }
            if (thumbs.ValueKind == JsonValueKind.Array)
            {
                string? best = null;
                foreach (var item in thumbs.EnumerateArray())
                {
                    if (item.TryGetProperty("url", out var u))
                        best = u.GetString();
                }
                if (!string.IsNullOrWhiteSpace(best)) return best;
            }
        }
        catch { }
        return null;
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
            if (_compressedThumbCache.Count > 240) _compressedThumbCache.Clear();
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
