using System.Windows;
using FloatingTools.App.Models;
using FloatingTools.App.Platform.Windows;

namespace FloatingTools.App.Services;

/// <summary>
/// The single place theme decisions are made and applied. Resolves the
/// effective theme (System/Dark/Light) via <see cref="IAppAppearanceResolver"/>
/// and swaps the active Colors.{Dark|Light}.xaml dictionary into the supplied
/// application resources — nothing else in the app touches
/// Application.Resources.MergedDictionaries for theme purposes.
/// </summary>
public sealed class ThemeService : IDisposable
{
    private readonly IAppAppearanceResolver _resolver;
    private readonly IWindowsThemeChangeNotifier _themeChangeNotifier;
    private readonly ResourceDictionary _applicationResources;
    private ResourceDictionary? _activeColorDictionary;
    private AppAppearanceStyle? _appliedStyle;
    private bool _disposed;

    public ThemeService(
        AppAppearanceMode initialMode,
        IAppAppearanceResolver resolver,
        IWindowsThemeChangeNotifier themeChangeNotifier,
        ResourceDictionary applicationResources,
        AppAppearanceStyle initialStyle = AppAppearanceStyle.Slate)
    {
        _resolver = resolver ?? throw new ArgumentNullException(nameof(resolver));
        _themeChangeNotifier = themeChangeNotifier
            ?? throw new ArgumentNullException(nameof(themeChangeNotifier));
        _applicationResources = applicationResources
            ?? throw new ArgumentNullException(nameof(applicationResources));

        _themeChangeNotifier.ThemeChanged += OnSystemThemeChanged;
        CurrentStyle = initialStyle;
        ApplyAppearance(initialMode);
    }

    /// <summary>The colour style in use (Slate, Paper, Ink, Mono, Graphite Tint), independent of the theme.</summary>
    public AppAppearanceStyle CurrentStyle { get; private set; }

    /// <summary>The pack URI of the dictionary a style uses in a theme. Graphite Tint is the base Colors file.</summary>
    public static Uri DictionaryFor(AppAppearanceStyle style, AppTheme theme) => new(
        style == AppAppearanceStyle.GraphiteTint
            ? $"pack://application:,,,/FloatingTools.App;component/SharedUi/Tokens/Colors.{theme}.xaml"
            : $"pack://application:,,,/FloatingTools.App;component/SharedUi/Tokens/Appearances/{style}.{theme}.xaml",
        UriKind.Absolute);

    /// <summary>Applies a colour style to the current theme. Safe to call repeatedly.</summary>
    public void ApplyStyle(AppAppearanceStyle style)
    {
        CurrentStyle = Enum.IsDefined(style) ? style : AppAppearanceStyle.Slate;
        ApplyEffectiveTheme(_resolver.Resolve(CurrentMode));
    }

    public AppAppearanceMode CurrentMode { get; private set; }

    public AppTheme? CurrentAppliedTheme { get; private set; }

    /// <summary>Resolves and applies the effective theme for the given mode. Safe to call repeatedly.</summary>
    public void ApplyAppearance(AppAppearanceMode mode)
    {
        CurrentMode = mode;
        ApplyEffectiveTheme(_resolver.Resolve(mode));
    }

    public void StartLiveWatcher(IntPtr windowHandle) =>
        _themeChangeNotifier.Start(windowHandle);

    private void OnSystemThemeChanged(object? sender, EventArgs e)
    {
        if (CurrentMode != AppAppearanceMode.System)
        {
            return;
        }

        ApplyEffectiveTheme(_resolver.Resolve(AppAppearanceMode.System));
    }

    private void ApplyEffectiveTheme(AppTheme theme)
    {
        if (CurrentAppliedTheme == theme && _appliedStyle == CurrentStyle)
        {
            return;
        }

        var newDictionary = new ResourceDictionary { Source = DictionaryFor(CurrentStyle, theme) };

        _applicationResources.MergedDictionaries.Add(newDictionary);

        if (_activeColorDictionary is not null)
        {
            _applicationResources.MergedDictionaries.Remove(_activeColorDictionary);
        }

        _activeColorDictionary = newDictionary;
        CurrentAppliedTheme = theme;
        _appliedStyle = CurrentStyle;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _themeChangeNotifier.ThemeChanged -= OnSystemThemeChanged;
        _themeChangeNotifier.Dispose();
    }
}
