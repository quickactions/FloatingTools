using FloatingTools.App.Models;
using FloatingTools.App.ViewModels;

namespace FloatingTools.App.Services.Operations;

/// <summary>
/// The appearance (System, Dark, Light) as an operation: the same setting Settings changes. It is
/// saved first and applied after (a setting that cannot be saved changes nothing), and the
/// result is checked against what the theme really shows.
/// </summary>
public sealed class AppearanceOperations
{
    private readonly SettingsViewModel _settings;
    private readonly Func<AppAppearanceMode> _appliedMode;
    private readonly Func<AppTheme?> _appliedTheme;

    public AppearanceOperations(SettingsViewModel settings, Func<AppAppearanceMode> appliedMode, Func<AppTheme?> appliedTheme)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _appliedMode = appliedMode ?? throw new ArgumentNullException(nameof(appliedMode));
        _appliedTheme = appliedTheme ?? throw new ArgumentNullException(nameof(appliedTheme));
    }

    /// <summary>The chosen appearance.</summary>
    public AppAppearanceMode Mode => _settings.SelectedAppearance;

    /// <summary>The theme the windows show now (System follows Windows).</summary>
    public AppTheme? AppliedTheme => _appliedTheme();

    /// <summary>Chooses an appearance. The value of a success says whether anything changed.</summary>
    public OperationResult<bool> Set(AppAppearanceMode mode)
    {
        if (!Enum.IsDefined(mode))
            return OperationResult<bool>.Failure(OperationStatus.InvalidInput, "There is no such appearance.");
        if (_settings.SelectedAppearance == mode) return OperationResult<bool>.Success(false);
        _settings.SelectedAppearance = mode;
        if (_settings.SelectedAppearance != mode)
            return OperationResult<bool>.Failure(OperationStatus.Failed, "The setting could not be saved; nothing changed.", "not-saved");
        return _appliedMode() == mode
            ? OperationResult<bool>.Success(true)
            : OperationResult<bool>.Failure(OperationStatus.Failed, "The setting was saved but the theme did not change.", "not-applied");
    }
}
