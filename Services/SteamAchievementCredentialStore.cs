using Windows.Security.Credentials;

namespace CrossroadsGameLauncher.Services;

public static class SteamAchievementCredentialStore
{
    private const string ResourceName = "Crossroads.Achievements";
    private const string UserName = "SteamWebApiKey";

    public static string? GetApiKey()
    {
        try
        {
            PasswordVault vault = new();
            PasswordCredential credential = vault.Retrieve(ResourceName, UserName);
            credential.RetrievePassword();
            return credential.Password;
        }
        catch
        {
            return null;
        }
    }

    public static void SaveApiKey(string? apiKey)
    {
        try
        {
            PasswordVault vault = new();
            foreach (PasswordCredential existing in vault.FindAllByResource(ResourceName))
            {
                vault.Remove(existing);
            }
        }
        catch
        {
            // No saved Steam achievement credential.
        }

        if (!string.IsNullOrWhiteSpace(apiKey))
        {
            PasswordVault vault = new();
            vault.Add(new PasswordCredential(ResourceName, UserName, apiKey.Trim()));
        }
    }
}
