using System.Globalization;
using System.Windows;
using Wpf.Ui.Appearance;
using WindowBackdropType = Wpf.Ui.Controls.WindowBackdropType;

namespace DuCom;

public partial class App
{
    internal void ApplyLanguage(string language)
    {
        string normalized = string.Equals(language, "zh-CN", StringComparison.OrdinalIgnoreCase) ? "zh-CN" : "en-US";
        CurrentLanguage = normalized;
        ResourceDictionary? existing = Resources.MergedDictionaries.FirstOrDefault(
            dictionary => dictionary.Source?.OriginalString.StartsWith("Resources/Languages/", StringComparison.OrdinalIgnoreCase) == true);
        if (existing is not null)
        {
            Resources.MergedDictionaries.Remove(existing);
        }

        CultureInfo culture = CultureInfo.GetCultureInfo(normalized);
        CultureInfo.CurrentCulture = culture;
        CultureInfo.CurrentUICulture = culture;
        Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri($"Resources/Languages/{normalized}.xaml", UriKind.Relative),
        });
    }

    private void LoadLanguageResources(string language) => ApplyLanguage(language);

    private static ApplicationTheme ResolveTheme(string requested)
    {
        if (string.Equals(requested, "Light", StringComparison.OrdinalIgnoreCase))
        {
            return ApplicationTheme.Light;
        }

        if (string.Equals(requested, "Dark", StringComparison.OrdinalIgnoreCase))
        {
            return ApplicationTheme.Dark;
        }

        return ApplicationThemeManager.GetSystemTheme() == SystemTheme.Light
            ? ApplicationTheme.Light
            : ApplicationTheme.Dark;
    }

    internal void ApplyTheme(string mode)
    {
        CurrentThemeMode = StartupOptions.NormalizeThemeMode(mode);
        ApplicationTheme theme = ResolveTheme(CurrentThemeMode);
        ApplicationThemeManager.Apply(theme, WindowBackdropType.Mica, false);
    }

    private void OnApplicationThemeChanged(ApplicationTheme currentApplicationTheme, System.Windows.Media.Color availableAccent) =>
        ApplyDuComColorTokens(currentApplicationTheme);

    private void ApplyDuComColorTokens(ApplicationTheme applicationTheme)
    {
        string tokenSuffix = applicationTheme == ApplicationTheme.Light ? "Light" : "Dark";
        System.Collections.ObjectModel.Collection<ResourceDictionary> dictionaries = Resources.MergedDictionaries;
        bool colorsFound = false;
        bool coverFound = false;
        for (int index = 0; index < dictionaries.Count; index++)
        {
            string? original = dictionaries[index].Source?.OriginalString;
            if (original is null)
            {
                continue;
            }

            string? replacement = null;
            if (original.Contains("DesignTokens.Colors", StringComparison.OrdinalIgnoreCase))
            {
                colorsFound = true;
                if (!original.Contains($".{tokenSuffix}.", StringComparison.Ordinal))
                {
                    replacement = $"Resources/DesignTokens.Colors.{tokenSuffix}.xaml";
                }
            }
            else if (original.Contains("CoverPalette", StringComparison.OrdinalIgnoreCase))
            {
                coverFound = true;
                if (!original.Contains($".{tokenSuffix}.", StringComparison.Ordinal))
                {
                    replacement = $"Resources/CoverPalette.{tokenSuffix}.xaml";
                }
            }

            if (replacement is not null)
            {
                dictionaries[index] = new ResourceDictionary
                {
                    Source = new Uri(replacement, UriKind.Relative),
                };
            }
        }

        if (!colorsFound)
        {
            DiagnosticLog?.Warning($"DuCom color token dictionary was not found when applying the {tokenSuffix} palette.");
        }

        if (!coverFound)
        {
            DiagnosticLog?.Warning($"DuCom cover palette dictionary was not found when applying the {tokenSuffix} palette.");
        }
    }
}
