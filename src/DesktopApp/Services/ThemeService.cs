using System.Windows;
using AndroidXYD.SharedContracts.Models;

namespace AndroidXYD.DesktopApp.Services;

public sealed class ThemeService
{
    public void ApplyTheme(AppThemeMode mode)
    {
        if (Application.Current is null)
        {
            return;
        }

        var resolvedMode = mode == AppThemeMode.System ? AppThemeMode.Dark : mode;
        var sourceUri = resolvedMode == AppThemeMode.Light
            ? new Uri("Themes/LightTheme.xaml", UriKind.Relative)
            : new Uri("Themes/DarkTheme.xaml", UriKind.Relative);

        var dictionaries = Application.Current.Resources.MergedDictionaries;
        var existingThemeIndex = -1;
        for (int i = 0; i < dictionaries.Count; i++)
        {
            var src = dictionaries[i].Source?.OriginalString;
            if (src is not null &&
                (src.EndsWith("Themes/DarkTheme.xaml", StringComparison.OrdinalIgnoreCase) ||
                 src.EndsWith("Themes/LightTheme.xaml", StringComparison.OrdinalIgnoreCase)))
            {
                existingThemeIndex = i;
                break;
            }
        }

        var newThemeDictionary = new ResourceDictionary { Source = sourceUri };
        if (existingThemeIndex >= 0)
        {
            dictionaries[existingThemeIndex] = newThemeDictionary;
        }
        else
        {
            dictionaries.Add(newThemeDictionary);
        }
    }
}
