using Hwans.Wpf.Theming;

namespace NetThrottle.App.Services;

/// <summary>Connects the theme names kept in the settings with the shared theme library.</summary>
public static class AppearanceService
{
    public static IReadOnlyList<string> Themes { get; } = Enum.GetNames<AppTheme>();
    public static IReadOnlyList<string> Glasses { get; } = Enum.GetNames<WindowGlass>();

    /// <summary>False on Windows versions that have no window background material.</summary>
    public static bool SupportsGlass => ThemeManager.SupportsGlass;

    static AppearanceService() => ThemeManager.UsePalette("pack://application:,,,/NetThrottle;component/Themes/");

    /// <summary>Applies the settings; a name that is not known counts as the default.</summary>
    public static void Apply(string? theme, string? glass)
    {
        ThemeManager.Glass = Enum.TryParse(glass, out WindowGlass wanted) ? wanted : WindowGlass.None;
        ThemeManager.Apply(Enum.TryParse(theme, out AppTheme preference) ? preference : AppTheme.System);
    }
}
