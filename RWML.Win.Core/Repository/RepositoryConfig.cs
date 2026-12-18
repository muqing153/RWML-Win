// ============================================================
// 文件：RWML.Win.Core/Repository/RepositoryConfig.cs
// 职责：定义仓储目录地址的来源与持久化方式，并统一校验地址必须为无凭据的 HTTPS。
// ============================================================

using Rwml.Win.Core.Properties;

namespace Rwml.Win.Core.Repository;

/// <summary>描述目录地址的来源与存储位置：环境变量、数据文件以及内置默认值。</summary>
public static class RepositoryConfig
{
    /// <summary>内置默认目录地址，仅在未配置任何覆盖值时使用。</summary>
    public const string OfficialWebsite = "https://rwpp-team.top/";
    public const string DefaultIndex = OfficialWebsite + "api/v1/index.json";
    public const string OfficialSearch = OfficialWebsite + "api/v1/search.json";
    /// <summary>允许通过 AppContext 数据项覆盖目录地址的键名。</summary>
    public const string Property = "rwml.repository.index";
    /// <summary>覆盖目录地址的最高优先级环境变量名。</summary>
    public const string EnvironmentVariable = "RWML_REPOSITORY_INDEX";
    /// <summary>数据目录下用于持久化目录地址的属性文件名。</summary>
    public const string FileName = "repository.properties";

    /// <summary>属性文件中保存目录地址所用的键。</summary>
    private const string Key = "index";

    /// <summary>返回数据目录下目录地址属性文件的完整路径。</summary>
    public static string File(string dataDirectory) => Path.Combine(dataDirectory, FileName);

    /// <summary>解析当前生效的目录地址，优先级为环境变量、AppContext 数据项、数据文件，最后是内置默认值。</summary>
    /// <param name="dataDirectory">数据目录；为 null 时跳过读取属性文件这一步。</param>
    /// <returns>校验通过的绝对 HTTPS 地址。</returns>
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

    /// <summary>把目录地址校验后写入数据目录下的属性文件，供下次启动时读取。</summary>
    /// <param name="dataDirectory">要写入属性文件的数据目录。</param>
    /// <param name="url">新的目录地址，必须先通过 HTTPS 校验。</param>
    public static void SetIndex(string dataDirectory, string url)
    {
        var uri = Validate(url);
        System.IO.Directory.CreateDirectory(dataDirectory);
        var properties = new JavaProperties();
        properties.Set(Key, uri.ToString());
        properties.Save(File(dataDirectory), "RWML extension repository");
    }

    /// <summary>把字符串解析为绝对地址并执行 HTTPS、主机、凭据与端口的完整校验。</summary>
    /// <param name="url">待校验的地址字符串。</param>
    /// <returns>校验通过的绝对 <see cref="Uri"/>。</returns>
    /// <exception cref="RepositoryException">地址为空、格式非法或不符合 HTTPS 约束时抛出。</exception>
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

    /// <summary>校验地址满足安全边界：必须 HTTPS、必须有主机、不得含凭据且只能使用 443 端口。</summary>
    /// <param name="uri">待校验的地址。</param>
    /// <param name="description">错误消息中用于说明该地址用途的前缀文本。</param>
    /// <exception cref="RepositoryException">任一约束被违反时抛出。</exception>
    internal static void RequireHttps(Uri uri, string description = "The repository")
    {
        // 明文 HTTP 一律拒绝，避免目录与归档在传输过程中被篡改。
        if (!uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase))
        {
            throw new RepositoryException(description + " must use HTTPS: " + uri);
        }

        if (string.IsNullOrWhiteSpace(uri.Host))
        {
            throw new RepositoryException(description + " address has no host: " + uri);
        }

        // URL 中内嵌的用户名/密码会被记录到日志与缓存键中，因此禁止出现凭据。
        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            throw new RepositoryException(description + " address must not contain credentials: " + uri);
        }

        if (!uri.IsDefaultPort && uri.Port != 443)
        {
            throw new RepositoryException(description + " must use the default HTTPS port: " + uri);
        }
    }

    /// <summary>从数据目录的属性文件读取目录地址；文件不存在或读取失败时返回 null。</summary>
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
