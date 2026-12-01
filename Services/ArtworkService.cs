using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using CrossroadsGameLauncher.Models;

namespace CrossroadsGameLauncher.Services;

public sealed record ArtworkResult(string Path, string Source);

public static class ArtworkService
{
    private static readonly HttpClient HttpClient = new()
    {
        Timeout = TimeSpan.FromSeconds(25)
    };

    private static readonly SemaphoreSlim IgdbTokenLock = new(1, 1);
    private static string? _igdbAccessToken;
    private static DateTimeOffset _igdbTokenExpiresAt;

    public static bool HasConfiguredProvider =>
        !string.IsNullOrWhiteSpace(CredentialStore.Get("SteamGridDB"))
        || (!string.IsNullOrWhiteSpace(CredentialStore.Get("IGDB.ClientId"))
            && !string.IsNullOrWhiteSpace(CredentialStore.Get("IGDB.ClientSecret")));

    public static string? GetSteamGridDbKey() => CredentialStore.Get("SteamGridDB");
    public static string? GetIgdbClientId() => CredentialStore.Get("IGDB.ClientId");
    public static string? GetIgdbClientSecret() => CredentialStore.Get("IGDB.ClientSecret");

    public static void SaveCredentials(string? steamGridDbKey, string? igdbClientId, string? igdbClientSecret)
    {
        CredentialStore.Save("SteamGridDB", steamGridDbKey);
        CredentialStore.Save("IGDB.ClientId", igdbClientId);
        CredentialStore.Save("IGDB.ClientSecret", igdbClientSecret);

        _igdbAccessToken = null;
        _igdbTokenExpiresAt = DateTimeOffset.MinValue;
    }

    public static async Task<ArtworkResult?> CacheArtworkAsync(GameEntry game, bool replaceExisting = false)
    {
        if (string.Equals(game.ArtworkSource, "Custom", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        if (!replaceExisting
            && !string.IsNullOrWhiteSpace(game.ArtworkPath)
            && File.Exists(game.ArtworkPath))
        {
            return null;
        }

        string? imageUrl = null;
        string source = "";

        string? steamGridKey = GetSteamGridDbKey();

        if (!string.IsNullOrWhiteSpace(steamGridKey))
        {
            imageUrl = await FindSteamGridDbImageAsync(game.Title, steamGridKey);

            if (!string.IsNullOrWhiteSpace(imageUrl))
            {
                source = "SteamGridDB";
            }
        }

        if (string.IsNullOrWhiteSpace(imageUrl))
        {
            string? clientId = GetIgdbClientId();
            string? clientSecret = GetIgdbClientSecret();

            if (!string.IsNullOrWhiteSpace(clientId) && !string.IsNullOrWhiteSpace(clientSecret))
            {
                imageUrl = await FindIgdbImageAsync(game.Title, clientId, clientSecret);

                if (!string.IsNullOrWhiteSpace(imageUrl))
                {
                    source = "IGDB";
                }
            }
        }

        if (string.IsNullOrWhiteSpace(imageUrl))
        {
            return null;
        }

        byte[] imageBytes;
        string extension;

        try
        {
            using HttpResponseMessage response = await HttpClient.GetAsync(
                imageUrl,
                HttpCompletionOption.ResponseHeadersRead);

            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            if (response.Content.Headers.ContentLength is long length && length > 20 * 1024 * 1024)
            {
                return null;
            }

            imageBytes = await response.Content.ReadAsByteArrayAsync();

            if (imageBytes.Length == 0 || imageBytes.Length > 20 * 1024 * 1024)
            {
                return null;
            }

            extension = GetImageExtension(response.Content.Headers.ContentType, imageUrl);
        }
        catch
        {
            return null;
        }

        string artworkDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Crossroads",
            "Artwork");

        Directory.CreateDirectory(artworkDirectory);

        string fileName = Path.GetFileName(game.Id) + extension;
        string destinationPath = Path.Combine(artworkDirectory, fileName);
        string temporaryPath = destinationPath + ".tmp";

        await File.WriteAllBytesAsync(temporaryPath, imageBytes);
        File.Move(temporaryPath, destinationPath, true);

        if (!string.IsNullOrWhiteSpace(game.ArtworkPath)
            && !string.Equals(game.ArtworkPath, destinationPath, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(game.ArtworkSource, "Custom", StringComparison.OrdinalIgnoreCase))
        {
            TryDeleteFile(game.ArtworkPath);
        }

        return new ArtworkResult(destinationPath, source);
    }

    private static async Task<string?> FindSteamGridDbImageAsync(string title, string apiKey)
    {
        try
        {
            string searchUrl = "https://www.steamgriddb.com/api/v2/search/autocomplete/"
                               + Uri.EscapeDataString(title);

            using HttpRequestMessage searchRequest = new(HttpMethod.Get, searchUrl);
            searchRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);

            using HttpResponseMessage searchResponse = await HttpClient.SendAsync(searchRequest);

            if (searchResponse.StatusCode == HttpStatusCode.Unauthorized
                || !searchResponse.IsSuccessStatusCode)
            {
                return null;
            }

            using JsonDocument searchDocument = JsonDocument.Parse(await searchResponse.Content.ReadAsStringAsync());

            if (!searchDocument.RootElement.TryGetProperty("data", out JsonElement searchData)
                || searchData.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            JsonElement matchedGame = default;
            string normalizedTitle = NormalizeTitle(title);

            foreach (JsonElement candidate in searchData.EnumerateArray())
            {
                string? candidateName = GetString(candidate, "name");

                if (string.Equals(NormalizeTitle(candidateName ?? ""), normalizedTitle, StringComparison.Ordinal))
                {
                    matchedGame = candidate;
                    break;
                }
            }

            if (matchedGame.ValueKind != JsonValueKind.Object
                || !matchedGame.TryGetProperty("id", out JsonElement gameId)
                || !gameId.TryGetInt32(out int numericId))
            {
                return null;
            }

            string gridsUrl = "https://www.steamgriddb.com/api/v2/grids/game/"
                              + numericId
                              + "?dimensions=600x900&types=static&limit=1";

            using HttpRequestMessage gridsRequest = new(HttpMethod.Get, gridsUrl);
            gridsRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);

            using HttpResponseMessage gridsResponse = await HttpClient.SendAsync(gridsRequest);

            if (!gridsResponse.IsSuccessStatusCode)
            {
                return null;
            }

            using JsonDocument gridsDocument = JsonDocument.Parse(await gridsResponse.Content.ReadAsStringAsync());

            if (!gridsDocument.RootElement.TryGetProperty("data", out JsonElement gridsData)
                || gridsData.ValueKind != JsonValueKind.Array
                || gridsData.GetArrayLength() == 0)
            {
                return null;
            }

            return GetString(gridsData[0], "url");
        }
        catch
        {
            return null;
        }
    }

    private static async Task<string?> FindIgdbImageAsync(string title, string clientId, string clientSecret)
    {
        try
        {
            string? accessToken = await GetIgdbAccessTokenAsync(clientId, clientSecret);

            if (string.IsNullOrWhiteSpace(accessToken))
            {
                return null;
            }

            string safeTitle = title.Replace("\\", " ", StringComparison.Ordinal)
                .Replace("\"", " ", StringComparison.Ordinal)
                .Trim();

            string query = "search \"" + safeTitle + "\"; fields name,cover.image_id; limit 20;";

            using HttpRequestMessage request = new(
                HttpMethod.Post,
                "https://api.igdb.com/v4/games");

            request.Headers.Add("Client-ID", clientId);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            request.Content = new StringContent(query, Encoding.UTF8, "text/plain");

            using HttpResponseMessage response = await HttpClient.SendAsync(request);

            if (response.StatusCode == HttpStatusCode.Unauthorized)
            {
                _igdbAccessToken = null;
                return null;
            }

            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            string normalizedTitle = NormalizeTitle(title);

            foreach (JsonElement candidate in document.RootElement.EnumerateArray())
            {
                if (!string.Equals(
                    NormalizeTitle(GetString(candidate, "name") ?? ""),
                    normalizedTitle,
                    StringComparison.Ordinal))
                {
                    continue;
                }

                if (!candidate.TryGetProperty("cover", out JsonElement cover)
                    || !cover.TryGetProperty("image_id", out JsonElement imageIdElement))
                {
                    continue;
                }

                string? imageId = imageIdElement.GetString();

                if (!string.IsNullOrWhiteSpace(imageId))
                {
                    return "https://images.igdb.com/igdb/image/upload/t_cover_big/"
                           + Uri.EscapeDataString(imageId)
                           + ".jpg";
                }
            }
        }
        catch
        {
            return null;
        }

        return null;
    }

    private static async Task<string?> GetIgdbAccessTokenAsync(string clientId, string clientSecret)
    {
        if (!string.IsNullOrWhiteSpace(_igdbAccessToken)
            && DateTimeOffset.UtcNow < _igdbTokenExpiresAt)
        {
            return _igdbAccessToken;
        }

        await IgdbTokenLock.WaitAsync();

        try
        {
            if (!string.IsNullOrWhiteSpace(_igdbAccessToken)
                && DateTimeOffset.UtcNow < _igdbTokenExpiresAt)
            {
                return _igdbAccessToken;
            }

            using HttpRequestMessage request = new(
                HttpMethod.Post,
                "https://id.twitch.tv/oauth2/token");

            request.Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["client_id"] = clientId,
                ["client_secret"] = clientSecret,
                ["grant_type"] = "client_credentials"
            });

            using HttpResponseMessage response = await HttpClient.SendAsync(request);

            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

            if (!document.RootElement.TryGetProperty("access_token", out JsonElement tokenElement)
                || !document.RootElement.TryGetProperty("expires_in", out JsonElement expiresElement))
            {
                return null;
            }

            string? token = tokenElement.GetString();

            if (string.IsNullOrWhiteSpace(token) || !expiresElement.TryGetInt32(out int expiresIn))
            {
                return null;
            }

            _igdbAccessToken = token;
            _igdbTokenExpiresAt = DateTimeOffset.UtcNow.AddSeconds(Math.Max(60, expiresIn - 120));
            return _igdbAccessToken;
        }
        catch
        {
            return null;
        }
        finally
        {
            IgdbTokenLock.Release();
        }
    }

    private static string GetImageExtension(MediaTypeHeaderValue? contentType, string imageUrl)
    {
        string? mediaType = contentType?.MediaType?.ToLowerInvariant();

        if (mediaType == "image/png")
        {
            return ".png";
        }

        if (mediaType == "image/webp")
        {
            return ".webp";
        }

        if (mediaType == "image/jpeg" || mediaType == "image/jpg")
        {
            return ".jpg";
        }

        string extension = Path.GetExtension(new Uri(imageUrl).AbsolutePath).ToLowerInvariant();

        return extension is ".png" or ".webp" ? extension : ".jpg";
    }

    private static string NormalizeTitle(string title)
    {
        return new string(title
            .Where(char.IsLetterOrDigit)
            .Select(char.ToLowerInvariant)
            .ToArray());
    }

    private static string? GetString(JsonElement element, string propertyName)
    {
        return element.TryGetProperty(propertyName, out JsonElement value)
               && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // A stale image cache file can be cleaned up later.
        }
    }
}
