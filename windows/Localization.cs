// SPDX-License-Identifier: GPL-2.0-only
using System.Globalization;
using System.Reflection;
using System.Text.Json;

namespace AsusX571Fan;

internal static class Localization
{
    private static readonly Dictionary<string, Dictionary<string, string>> Catalog = Load();

    private static Dictionary<string, Dictionary<string, string>> Load()
    {
        using var resource = Assembly.GetExecutingAssembly().GetManifestResourceStream("AsusX571Fan.Translations.json")
            ?? throw new InvalidOperationException("The app translation catalog is missing.");
        return JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, string>>>(resource)
            ?? throw new InvalidOperationException("The app translation catalog is empty.");
    }

    internal static bool IsRightToLeft => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";

    internal static string Text(string key, params object[] values)
    {
        var language = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
        string? translated = null;
        if (Catalog.TryGetValue(language, out var local))
            local.TryGetValue(key, out translated);
        return string.Format(CultureInfo.CurrentCulture, translated ?? Catalog["en"][key], values);
    }
}

internal sealed class LocalizedHardwareException(string messageKey) : Exception(messageKey)
{
    internal string MessageKey { get; } = messageKey;
}
