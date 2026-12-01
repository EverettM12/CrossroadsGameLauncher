using System.Net.Http.Headers;
using System.Text.Json;

namespace CrossroadsGameLauncher.Services;

public sealed record SteamGridDbGame(int Id, string Name)
{
    public string PageUrl => "https://www.steamgriddb.com/game/" + Id;
}

public sealed record SteamGridDbArtwork(
    int Id,
    string Url,
    string ThumbnailUrl,
    string Style,
    string Author,
    int Score);

public sealed record ArtworkCacheResult(string Path, string Source);

public static class ArtworkService
{
    private static readonly HttpClient HttpClient = new()
    {
        Timeout = TimeSpan.FromSeconds(25)
    };

    private const string ApiBaseUrl = "https://www.steamgriddb.com/api/v2/";
    private const int MaximumArtworkBytes = 20 * 1024 * 1024;

    public static string? GetApiKey()
    {
        return CredentialStore.Get("SteamGridDB");
    }

    public static bool HasApiKey()
    {
        return !string.IsNullOrWhiteSpace(GetApiKey());
    }

    public static void SaveApiKey(string? apiKey)
    {
        CredentialStore.Save("SteamGridDB", apiKey);

        // Remove credentials from the retired IGDB/Twitch integration.
        CredentialStore.Remove("IGDB.ClientId");
        CredentialStore.Remove("IGDB.ClientSecret");
    }

    public static async Task<List<SteamGridDbGame>> SearchGamesAsync(string title)
    {
        string apiKey = GetRequiredApiKey();
        string url = ApiBaseUrl + "search/autocomplete/" + Uri.EscapeDataString(title);

        using HttpRequestMessage request = CreateAuthorizedRequest(url, apiKey);
        using HttpResponseMessage response = await HttpClient.SendAsync(request);
        await EnsureSuccessAsync(response);

        using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        if (!document.RootElement.TryGetProperty("data", out JsonElement data)
            || data.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        List<SteamGridDbGame> results = [];

        foreach (JsonElement item in data.EnumerateArray())
        {
            if (!item.TryGetProperty("id", out JsonElement idElement)
                || !idElement.TryGetInt32(out int id))
            {
                continue;
            }

            string? name = GetString(item, "name");

            if (!string.IsNullOrWhiteSpace(name))
            {
                results.Add(new SteamGridDbGame(id, name));
            }

            if (results.Count >= 20)
            {
                break;
            }
        }

        return results;
    }

    public static async Task<List<SteamGridDbArtwork>> GetGridArtworkAsync(int gameId)
    {
        string apiKey = GetRequiredApiKey();

        string url = ApiBaseUrl
                     + "grids/game/"
                     + gameId
                     + "?dimensions=600x900&types=static&nsfw=false&limit=50";

        using HttpRequestMessage request = CreateAuthorizedRequest(url, apiKey);
        using HttpResponseMessage response = await HttpClient.SendAsync(request);
        await EnsureSuccessAsync(response);

        using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        if (!document.RootElement.TryGetProperty("data", out JsonElement data)
            || data.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        List<SteamGridDbArtwork> results = [];

        foreach (JsonElement item in data.EnumerateArray())
        {
            string? imageUrl = GetString(item, "url");

            if (string.IsNullOrWhiteSpace(imageUrl)
                || !Uri.TryCreate(imageUrl, UriKind.Absolute, out Uri? parsedUri)
                || parsedUri.Scheme != Uri.UriSchemeHttps)
            {
                continue;
            }

            string thumbnailUrl = GetString(item, "thumb") ?? imageUrl;

            results.Add(new SteamGridDbArtwork(
                GetInt32(item, "id"),
                imageUrl,
                thumbnailUrl,
                GetString(item, "style") ?? "Artwork",
                GetString(item, "author") ?? "SteamGridDB contributor",
                GetInt32(item, "score")));

            if (results.Count >= 50)
            {
                break;
            }
        }

        return results;
    }

    public static async Task<ArtworkCacheResult> DownloadSelectedArtworkAsync(
        string gameId,
        SteamGridDbArtwork artwork)
    {
        if (!Uri.TryCreate(artwork.Url, UriKind.Absolute, out Uri? uri)
            || uri.Scheme != Uri.UriSchemeHttps)
        {
            throw new InvalidOperationException("SteamGridDB returned an invalid artwork URL.");
        }

        using HttpResponseMessage response = await HttpClient.GetAsync(
            uri,
            HttpCompletionOption.ResponseHeadersRead);

        await EnsureSuccessAsync(response);

        string? mediaType = response.Content.Headers.ContentType?.MediaType;

        if (mediaType is null || !mediaType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("The selected SteamGridDB item is not an image.");
        }

        if (response.Content.Headers.ContentLength is long length && length > MaximumArtworkBytes)
        {
            throw new InvalidOperationException("The selected image is larger than the 20 MB cache limit.");
        }

        byte[] imageBytes = await response.Content.ReadAsByteArrayAsync();

        if (imageBytes.Length == 0 || imageBytes.Length > MaximumArtworkBytes)
        {
            throw new InvalidOperationException("The selected image is empty or larger than the 20 MB cache limit.");
        }

        string extension = GetImageExtension(mediaType, uri);
        string artworkDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Crossroads",
            "Artwork");

        Directory.CreateDirectory(artworkDirectory);

        // Keep each selected version as its own file so the previous image is
        // preserved if the new download fails.
        string destinationPath = Path.Combine(
            artworkDirectory,
            gameId + "-" + artwork.Id + "-" + Guid.NewGuid().ToString("N") + extension);

        string temporaryPath = destinationPath + ".tmp";

        await File.WriteAllBytesAsync(temporaryPath, imageBytes);
        File.Move(temporaryPath, destinationPath);

        return new ArtworkCacheResult(destinationPath, "SteamGridDB");
    }

    private static HttpRequestMessage CreateAuthorizedRequest(string url, string apiKey)
    {
        HttpRequestMessage request = new(HttpMethod.Get, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        return request;
    }

    private static string GetRequiredApiKey()
    {
        string? apiKey = GetApiKey();

        if (string.IsNullOrWhiteSpace(apiKey))
        {
            throw new InvalidOperationException("Add your SteamGridDB API key in the library menu first.");
        }

        return apiKey;
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage response)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        if (response.StatusCode == System.Net.HttpStatusCode.Unauthorized
            || response.StatusCode == System.Net.HttpStatusCode.Forbidden)
        {
            throw new InvalidOperationException("SteamGridDB rejected the API key. Check it in Artwork Settings.");
        }

        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            throw new InvalidOperationException("SteamGridDB did not find a matching game or artwork.");
        }

        throw new HttpRequestException(
            "SteamGridDB returned HTTP " + (int)response.StatusCode + " (" + response.ReasonPhrase + ").");
    }

    private static string GetImageExtension(string mediaType, Uri uri)
    {
        return mediaType.ToLowerInvariant() switch
        {
            "image/png" => ".png",
            "image/webp" => ".webp",
            "image/jpeg" => ".jpg",
            "image/jpg" => ".jpg",
            _ => Path.GetExtension(uri.AbsolutePath).ToLowerInvariant() is ".png" or ".webp"
                ? Path.GetExtension(uri.AbsolutePath).ToLowerInvariant()
                : ".jpg"
        };
    }

    private static string? GetString(JsonElement element, string propertyName)
    {
        return element.TryGetProperty(propertyName, out JsonElement value)
               && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
    }

    private static int GetInt32(JsonElement element, string propertyName)
    {
        return element.TryGetProperty(propertyName, out JsonElement value)
               && value.TryGetInt32(out int result)
            ? result
            : 0;
    }
}
