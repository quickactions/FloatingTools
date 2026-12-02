namespace FloatingTools.App.Models;

/// <summary>
/// One purpose's override. Both empty: the application default. A provider without a model:
/// that provider's recommended model. A model is always stored with its provider.
/// </summary>
public sealed class AiToolSettings
{
    public string? Provider { get; set; }

    public string? Model { get; set; }

    /// <summary>Written by earlier versions (per-tool keys); read once by the migration, then ignored.</summary>
    public bool UseAppCredentials { get; set; } = true;

    /// <summary>Written by earlier versions; read once by the migration, then ignored.</summary>
    public bool IsModelSelectionInitialized { get; set; }

    public bool IsInherited => string.IsNullOrWhiteSpace(Provider) && string.IsNullOrWhiteSpace(Model);

    public void Clear()
    {
        Provider = null;
        Model = null;
    }
}
