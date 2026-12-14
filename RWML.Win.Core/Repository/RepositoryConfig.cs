using Rwml.Win.Core.Properties;

namespace Rwml.Win.Core.Repository;

/// <summary>Where the catalog address comes from and how it is stored.</summary>
public static class RepositoryConfig
{
    public const string DefaultIndex = "https://rwpp-team.top/api/v1/index.json";
    public const string Property = "rwml.repository.index";
    public const string EnvironmentVariable = "RWML_REPOSITORY_INDEX";
    public const string FileName = "repository.properties";

    private const string Key = "index";

    public static string File(string dataDirectory) => Path.Combine(dataDirectory, FileName);

    /// <summary>Resolve the active catalog address: environment, data file, then built-in default.</summary>
    public static Uri Index(string? dataDirectory)
    {
        var over = System.Environment.GetEnvironmentVariable(EnvironmentVariable);
        if (string.IsNullOrWhiteSpace(over))
        {
            over = AppContext.GetData(Property) as string;
        }

        if (string.IsNullOrWhiteSpace(over) && dataDirectory is not null)
        {
            over = Read(dataDirectory);
        }

        return Validate(string.IsNullOrWhiteSpace(over) ? DefaultIndex : over);
    }

    public static void SetIndex(string dataDirectory, string url)
    {
        var uri = Validate(url);
        System.IO.Directory.CreateDirectory(dataDirectory);
        var properties = new JavaProperties();
        properties.Set(Key, uri.ToString());
        properties.Save(File(dataDirectory), "RWML extension repository");
    }

    public static Uri Validate(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            throw new RepositoryException("The extension repository address is empty");
        }

        Uri uri;
        try
        {
            uri = new Uri(url.Trim(), UriKind.Absolute);
        }
        catch (UriFormatException invalid)
        {
            throw new RepositoryException("The extension repository address is invalid: " + url, invalid);
        }

        RequireHttps(uri, "The extension repository");
        return uri;
    }

    internal static void RequireHttps(Uri uri, string description = "The repository")
    {
        if (!uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase))
        {
            throw new RepositoryException(description + " must use HTTPS: " + uri);
        }

        if (string.IsNullOrWhiteSpace(uri.Host))
        {
            throw new RepositoryException(description + " address has no host: " + uri);
        }

        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            throw new RepositoryException(description + " address must not contain credentials: " + uri);
        }

        if (!uri.IsDefaultPort && uri.Port != 443)
        {
            throw new RepositoryException(description + " must use the default HTTPS port: " + uri);
        }
    }

    private static string? Read(string dataDirectory)
    {
        var file = File(dataDirectory);
        if (!System.IO.File.Exists(file))
        {
            return null;
        }

        try
        {
            return JavaProperties.LoadFile(file).Get(Key);
        }
        catch (IOException)
        {
            return null;
        }
    }
}
