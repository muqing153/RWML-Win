using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using Rwml.Win.Core.Game;
using Rwml.Win.Core.Launch;
using Rwml.Win.Launcher.Localization;

namespace Rwml.Win.Launcher.Services;

internal enum SteamLaunchOptionsState
{
    Unavailable,
    Removed,
    Configured,
    DifferentRwmlCommand,
}

internal static partial class SteamLaunchOptions
{
    private static readonly string[] AppPath = ["UserLocalConfigStore", "Software", "Valve", "Steam", "apps", GameLocator.SteamAppId];
    private const ulong SteamIdBase = 76561197960265728;
    private sealed record OptionLocation(Match? Value, int SteamEnd, int AppsEnd, int AppEnd);

    internal static uint ActiveAccount()
    {
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            using var root = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, view);
            using var activeProcess = root.OpenSubKey(@"Software\Valve\Steam\ActiveProcess");
            if (activeProcess?.GetValue("ActiveUser") is int account && account != 0)
                return unchecked((uint)account);
        }

        return 0;
    }

    internal static uint ResolveAccount(string steamClient)
    {
        var active = ActiveAccount();
        if (active != 0) return active;

        var root = Path.GetDirectoryName(steamClient)!;
        var users = Path.Combine(root, "config", "loginusers.vdf");
        if (File.Exists(users))
        {
            using var steam = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            using var stream = new FileStream(users, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            var account = ReadLoginAccount(reader.ReadToEnd(), steam?.GetValue("AutoLoginUser") as string);
            if (account != 0) return account;
        }

        var userdata = Path.Combine(root, "userdata");
        if (!Directory.Exists(userdata)) return 0;

        uint onlyAccount = 0;
        foreach (var directory in Directory.EnumerateDirectories(userdata))
        {
            if (!uint.TryParse(Path.GetFileName(directory), NumberStyles.None, CultureInfo.InvariantCulture, out var account)
                || account == 0 || !File.Exists(ConfigurationPath(steamClient, account)))
                continue;

            if (onlyAccount != 0) return 0;
            onlyAccount = account;
        }
        return onlyAccount;
    }

    internal static uint ReadLoginAccount(string text, string? autoLogin)
    {
        var accounts = new List<(uint Id, string? Name, bool Recent)>();
        var tokens = Tokenize(text);
        var sections = new List<string>();
        string? accountName = null;
        var recent = false;
        for (var index = 0; index < tokens.Length; index++)
        {
            var key = tokens[index];
            if (key.Value == "}")
            {
                if (sections.Count == 0) return 0;
                if (sections.Count == 2 && sections[0].Equals("users", StringComparison.OrdinalIgnoreCase))
                {
                    if (ulong.TryParse(sections[1], NumberStyles.None, CultureInfo.InvariantCulture, out var id)
                        && id > SteamIdBase && id - SteamIdBase <= uint.MaxValue)
                        accounts.Add(((uint)(id - SteamIdBase), accountName, recent));
                    accountName = null;
                    recent = false;
                }
                sections.RemoveAt(sections.Count - 1);
                continue;
            }

            if (!key.Groups["quoted"].Success || ++index == tokens.Length) return 0;
            var name = key.Groups["quoted"].Value;
            var value = tokens[index];
            if (value.Value == "{") sections.Add(name);
            else if (!value.Groups["quoted"].Success) return 0;
            else if (sections.Count == 2 && sections[0].Equals("users", StringComparison.OrdinalIgnoreCase))
            {
                if (name.Equals("AccountName", StringComparison.OrdinalIgnoreCase)) accountName = Decode(value);
                if (name.Equals("MostRecent", StringComparison.OrdinalIgnoreCase)) recent = Decode(value) == "1";
            }
        }

        if (sections.Count != 0) return 0;
        var automatic = accounts.Where(account => !string.IsNullOrWhiteSpace(autoLogin)
            && string.Equals(account.Name, autoLogin, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (automatic.Length == 1) return automatic[0].Id;
        var lastUsed = accounts.Where(account => account.Recent).ToArray();
        if (lastUsed.Length == 1) return lastUsed[0].Id;
        return accounts.Count == 1 ? accounts[0].Id : 0;
    }

    private static string ConfigurationPath(string steamClient, uint account) =>
        Path.Combine(Path.GetDirectoryName(steamClient)!, "userdata", account.ToString(CultureInfo.InvariantCulture),
            "config", "localconfig.vdf");

    internal static SteamLaunchOptionsState Read(string steamClient, string expected)
    {
        try
        {
            var account = ResolveAccount(steamClient);
            if (account == 0) return SteamLaunchOptionsState.Unavailable;
            var path = ConfigurationPath(steamClient, account);
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            var options = ReadAppOptions(reader.ReadToEnd());
            if (options is null) return SteamLaunchOptionsState.Unavailable;

            options = options.Trim();
            if (options.Equals(expected, StringComparison.OrdinalIgnoreCase)
                || (options.StartsWith(expected, StringComparison.OrdinalIgnoreCase)
                    && options.Length > expected.Length && char.IsWhiteSpace(options[expected.Length])))
                return SteamLaunchOptionsState.Configured;

            return options.Contains(LaunchService.SteamCommandOption, StringComparison.OrdinalIgnoreCase)
                ? SteamLaunchOptionsState.DifferentRwmlCommand
                : SteamLaunchOptionsState.Removed;
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return SteamLaunchOptionsState.Unavailable;
        }
    }

    internal static string? ReadAppOptions(string text)
    {
        var location = FindAppOptions(text);
        return location is null ? null : Decode(location.Value);
    }

    private static string Decode(Match? value) => value is null ? string.Empty
        : EscapedVdfCharacter().Replace(value.Groups["quoted"].Value, "$1");

    internal static void Write(string steamClient, uint account, string options, bool enable)
    {
        if (account == 0) throw new InvalidOperationException(Strings.SteamLaunchOptionsReadFailed);
        SteamEntry.RequireSteamStopped();
        var path = ConfigurationPath(steamClient, account);
        // The elevated writer only accepts a regular Steam config file and directory tree.
        for (var component = path; component is not null; component = Path.GetDirectoryName(component))
        {
            if (File.GetAttributes(component).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException(Strings.SteamLaunchOptionsReadFailed);
        }

        string text;
        System.Text.Encoding encoding;
        using (var reader = new StreamReader(path))
        {
            text = reader.ReadToEnd();
            encoding = reader.CurrentEncoding;
        }

        var updated = UpdateAppOptions(text, options, enable);
        if (updated == text) return;
        var temporary = path + ".rwml-" + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, updated, encoding);
            SteamEntry.RequireSteamStopped();
            if (File.ReadAllText(path) != text)
                throw new IOException(Strings.SteamEntryChangeFailed);
            File.Replace(temporary, path, null);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    internal static string UpdateAppOptions(string text, string expected, bool enable)
    {
        var location = FindAppOptions(text) ?? throw new InvalidDataException(Strings.SteamLaunchOptionsInvalidFile);
        var previous = Decode(location.Value);
        var rwml = RwmlCommand().Match(previous);
        if (!rwml.Success && previous.Contains(LaunchService.SteamCommandOption, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(Strings.SteamLaunchOptionsConflict);

        var original = rwml.Success ? rwml.Groups["original"].Value : previous;
        if (!enable && !rwml.Success) return text;
        if (enable && original.Contains("%command%", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(Strings.SteamLaunchOptionsConflict);

        var updated = enable ? expected + (original.Length == 0 ? "" : " " + original) : original;
        if (updated == previous) return text;
        var quoted = "\"" + updated.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
        if (location.Value is { } value)
            return text[..value.Index] + quoted + text[(value.Index + value.Length)..];

        var newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var field = $"\"LaunchOptions\"\t\t{quoted}";
        if (location.AppEnd >= 0) return text.Insert(location.AppEnd, $"{newline}\t\t\t\t\t\t{field}{newline}\t\t\t\t\t");

        var app = $"{newline}\t\t\t\t\t\"{GameLocator.SteamAppId}\"{newline}\t\t\t\t\t{{"
            + $"{newline}\t\t\t\t\t\t{field}{newline}\t\t\t\t\t}}";
        if (location.AppsEnd >= 0) return text.Insert(location.AppsEnd, app + newline + "\t\t\t\t");

        return text.Insert(location.SteamEnd,
            $"{newline}\t\t\t\t\"apps\"{newline}\t\t\t\t{{{app}{newline}\t\t\t\t}}{newline}\t\t\t");
    }

    private static OptionLocation? FindAppOptions(string text)
    {
        var tokens = Tokenize(text);
        var sections = new List<string>();
        var steamEnd = -1;
        var appsEnd = -1;
        var appEnd = -1;
        Match? options = null;
        for (var index = 0; index < tokens.Length; index++)
        {
            var key = tokens[index];
            if (key.Value == "}")
            {
                if (sections.Count == 0) return null;
                if (sections.SequenceEqual(AppPath, StringComparer.OrdinalIgnoreCase))
                {
                    if (appEnd >= 0) return null;
                    appEnd = key.Index;
                }
                else if (sections.SequenceEqual(AppPath.Take(AppPath.Length - 1), StringComparer.OrdinalIgnoreCase))
                {
                    if (appsEnd >= 0) return null;
                    appsEnd = key.Index;
                }
                else if (sections.SequenceEqual(AppPath.Take(AppPath.Length - 2), StringComparer.OrdinalIgnoreCase))
                {
                    if (steamEnd >= 0) return null;
                    steamEnd = key.Index;
                }
                sections.RemoveAt(sections.Count - 1);
                continue;
            }

            if (!key.Groups["quoted"].Success || ++index == tokens.Length) return null;
            var name = key.Groups["quoted"].Value;
            var value = tokens[index];
            if (value.Value == "{")
            {
                sections.Add(name);
            }
            else if (!value.Groups["quoted"].Success)
            {
                return null;
            }
            else if (name.Equals("LaunchOptions", StringComparison.OrdinalIgnoreCase)
                && sections.SequenceEqual(AppPath, StringComparer.OrdinalIgnoreCase))
            {
                if (options is not null) return null;
                options = value;
            }
        }

        return steamEnd >= 0 && sections.Count == 0 ? new OptionLocation(options, steamEnd, appsEnd, appEnd) : null;
    }

    [GeneratedRegex("""//[^\r\n]*|"(?<quoted>(?:\\.|[^"\\])*)"|[{}]|\S""")]
    private static partial Regex SteamTokens();

    private static Match[] Tokenize(string text) =>
        SteamTokens().Matches(text).Where(token => !token.Value.StartsWith("//", StringComparison.Ordinal)).ToArray();

    [GeneratedRegex("""\\(["\\])""")]
    private static partial Regex EscapedVdfCharacter();

    [GeneratedRegex("""^"[^"]+"(?: "[^"]+")? --rwml-shim --rwml-no-launcher --game-dir "[^"]+" --rwml-steam-command %command%(?: (?<original>[^\r\n]*))?$""",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RwmlCommand();
}
