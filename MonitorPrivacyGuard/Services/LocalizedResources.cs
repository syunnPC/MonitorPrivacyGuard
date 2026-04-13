using System;
using System.Globalization;
using Windows.ApplicationModel.Resources;
using Windows.Globalization;
using System.Runtime.InteropServices;
using System.Collections.Generic;

namespace MonitorPrivacyGuard.Services;

public static class LocalizedResources
{
    public const string JapaneseLanguageTag = "ja-JP";
    public const string EnglishLanguageTag = "en-US";

    private static readonly ResourceLoader s_resourceLoader = ResourceLoader.GetForViewIndependentUse();

    public static string NormalizeLanguageTag(string? languageTag)
    {
        return string.Equals(languageTag, EnglishLanguageTag, StringComparison.OrdinalIgnoreCase)
            ? EnglishLanguageTag
            : JapaneseLanguageTag;
    }

    public static void ApplyLanguage(string? languageTag)
    {
        string normalizedLanguage = NormalizeLanguageTag(languageTag);
        try
        {
            ApplicationLanguages.PrimaryLanguageOverride = normalizedLanguage;
        }
        catch (InvalidOperationException)
        {
            // Unpackaged or early startup contexts may not expose ApplicationLanguages.
        }

        CultureInfo culture = CultureInfo.GetCultureInfo(normalizedLanguage);
        CultureInfo.DefaultThreadCurrentCulture = culture;
        CultureInfo.DefaultThreadCurrentUICulture = culture;
    }

    public static string GetString(string key)
    {
        foreach (string candidateKey in EnumerateCandidateKeys(key))
        {
            try
            {
                string value = s_resourceLoader.GetString(candidateKey);
                if (!string.IsNullOrEmpty(value))
                {
                    return value;
                }
            }
            catch (COMException)
            {
            }
            catch (InvalidOperationException)
            {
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
}
