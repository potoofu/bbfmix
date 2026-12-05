using System.Globalization;
using Tomlyn;
using Tomlyn.Model;

namespace Bbfmix.Core.Config;

/// <summary>Thrown when a config or preset file can't be read. The message names the file and the problem.</summary>
public sealed class ConfigException(string message) : Exception(message);

/// <summary>
/// Small strict helpers over Tomlyn's table model: typed getters that report the file and
/// key on errors, and a check that rejects unknown keys (to catch typos).
/// </summary>
internal sealed class TomlReader(string source)
{
    public string Source { get; } = source;

    public TomlTable Parse(string text)
    {
        try
        {
            return TomlSerializer.Deserialize<TomlTable>(text) ?? new TomlTable();
        }
        catch (Exception ex) when (ex is not ConfigException)
        {
            throw Error($"is not valid TOML: {ex.Message}");
        }
    }

    public ConfigException Error(string message) => new($"{Source} {message}");

    public void OnlyKeys(TomlTable table, string where, params string[] allowed)
    {
        foreach (var key in table.Keys)
        {
            if (!allowed.Contains(key, StringComparer.Ordinal))
            {
                throw Error($"has an unknown key \"{key}\" in {where}. Allowed: {string.Join(", ", allowed)}.");
            }
        }
    }

    public TomlTable? Table(TomlTable table, string key, string where) => table.TryGetValue(key, out var value)
        ? value as TomlTable ?? throw Error($"expects a table for \"{key}\" in {where}.")
        : null;

    public string? String(TomlTable table, string key, string where) => table.TryGetValue(key, out var value)
        ? value as string ?? throw Error($"expects text for \"{key}\" in {where}.")
        : null;

    public bool? Bool(TomlTable table, string key, string where) => table.TryGetValue(key, out var value)
        ? value is bool b ? b : throw Error($"expects true or false for \"{key}\" in {where}.")
        : null;

    public double? Number(TomlTable table, string key, string where) => table.TryGetValue(key, out var value)
        ? value switch
        {
            long l => l,
            int i => i,
            double d when double.IsFinite(d) => d,
            float f when float.IsFinite(f) => f,
            _ => throw Error($"expects a number for \"{key}\" in {where}."),
        }
        : null;

    /// <summary>An array of tables (<c>[[key]]</c>); empty when missing.</summary>
    public IReadOnlyList<TomlTable> TableArray(TomlTable table, string key, string where) => table.TryGetValue(key, out var value)
        ? value switch
        {
            TomlTableArray array => [.. array],
            TomlTable single => [single],
            _ => throw Error($"expects [[{key}]] tables in {where}."),
        }
        : [];

    public IReadOnlyList<string> StringList(TomlTable table, string key, string where)
    {
        if (!table.TryGetValue(key, out var value))
        {
            return [];
        }

        if (value is not TomlArray array || array.Any(item => item is not string))
        {
            throw Error($"expects a list of text for \"{key}\" in {where}.");
        }

        return [.. array.Cast<string>()];
    }
}

/// <summary>Formatting of TOML values for the hand-written files bbfmix produces.</summary>
internal static class TomlText
{
    public static string Quote(string value) =>
        "\"" + value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal)
            .Replace("\n", "\\n", StringComparison.Ordinal) + "\"";

    public static string Number(double value) => value.ToString("0.0##", CultureInfo.InvariantCulture);

    public static string Bool(bool value) => value ? "true" : "false";
}
