using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Xml.Linq;

namespace MonitorPrivacyGuard.Services;

public static class LocalizedResources
{
    public const string JapaneseLanguageTag = "ja-JP";
    public const string EnglishLanguageTag = "en-US";

    private static readonly ConcurrentDictionary<string, IReadOnlyDictionary<string, string>> s_resourceCache = [];

    public static string NormalizeLanguageTag(string? languageTag)
    {
        return string.Equals(languageTag, EnglishLanguageTag, StringComparison.OrdinalIgnoreCase)
            ? EnglishLanguageTag
            : JapaneseLanguageTag;
    }

    public static void ApplyLanguage(string? languageTag)
    {
        string normalizedLanguage = NormalizeLanguageTag(languageTag);
        CultureInfo culture = CultureInfo.GetCultureInfo(normalizedLanguage);
        CultureInfo.CurrentCulture = culture;
        CultureInfo.CurrentUICulture = culture;
        CultureInfo.DefaultThreadCurrentCulture = culture;
        CultureInfo.DefaultThreadCurrentUICulture = culture;
    }

    public static string GetString(string key)
    {
        IReadOnlyDictionary<string, string> resources = GetResourcesForCurrentLanguage();
        foreach (string candidateKey in EnumerateCandidateKeys(key))
        {
            if (resources.TryGetValue(candidateKey, out string? value) &&
                !string.IsNullOrEmpty(value))
            {
                return value;
            }
        }

        return key;
    }

    public static string Format(string key, params object[] arguments)
    {
        string format = GetString(key);
        return arguments.Length == 0
            ? format
            : string.Format(CultureInfo.CurrentUICulture, format, arguments);
    }

    private static IEnumerable<string> EnumerateCandidateKeys(string key)
    {
        yield return key;

        string normalizedPathKey = key.Replace('.', '/');
        if (!string.Equals(normalizedPathKey, key, StringComparison.Ordinal))
        {
            yield return normalizedPathKey;
        }

        if (!normalizedPathKey.StartsWith("Resources/", StringComparison.Ordinal))
        {
            yield return $"Resources/{normalizedPathKey}";
        }
    }

    private static IReadOnlyDictionary<string, string> GetResourcesForCurrentLanguage()
    {
        string languageTag = NormalizeLanguageTag(CultureInfo.CurrentUICulture.Name);
        return s_resourceCache.GetOrAdd(languageTag, LoadResources);
    }

    private static IReadOnlyDictionary<string, string> LoadResources(string languageTag)
    {
        string resourcePath = Path.Combine(AppContext.BaseDirectory, "Strings", languageTag, "Resources.resw");
        if (!File.Exists(resourcePath) && !string.Equals(languageTag, JapaneseLanguageTag, StringComparison.OrdinalIgnoreCase))
        {
            resourcePath = Path.Combine(AppContext.BaseDirectory, "Strings", JapaneseLanguageTag, "Resources.resw");
        }

        if (!File.Exists(resourcePath))
        {
            return new Dictionary<string, string>(StringComparer.Ordinal);
        }

        try
        {
            XDocument document = XDocument.Load(resourcePath);
            Dictionary<string, string> resources = new(StringComparer.Ordinal);
            foreach (XElement dataElement in document.Root?.Elements("data") ?? [])
            {
                string? name = dataElement.Attribute("name")?.Value;
                string? value = dataElement.Element("value")?.Value;
                if (!string.IsNullOrWhiteSpace(name) && value is not null)
                {
                    resources[name] = value;
                }
            }

            return resources;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Xml.XmlException)
        {
            return new Dictionary<string, string>(StringComparer.Ordinal);
        }
    }
}
