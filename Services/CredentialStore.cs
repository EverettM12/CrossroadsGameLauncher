using Windows.Security.Credentials;

namespace CrossroadsGameLauncher.Services;

public static class CredentialStore
{
    private const string ResourceName = "Crossroads.GameArtwork";

    public static string? Get(string userName)
    {
        try
        {
            PasswordVault vault = new();
            PasswordCredential credential = vault.Retrieve(ResourceName, userName);
            credential.RetrievePassword();
            return credential.Password;
        }
        catch
        {
            return null;
        }
    }

    public static void Save(string userName, string? password)
    {
        PasswordVault vault = new();

        try
        {
            foreach (PasswordCredential existing in vault.FindAllByResource(ResourceName))
            {
                if (string.Equals(existing.UserName, userName, StringComparison.OrdinalIgnoreCase))
                {
                    vault.Remove(existing);
                }
            }
        }
        catch
        {
            // There may not be an existing credential for this name.
        }

        if (!string.IsNullOrWhiteSpace(password))
        {
            vault.Add(new PasswordCredential(ResourceName, userName, password.Trim()));
        }
    }
}
