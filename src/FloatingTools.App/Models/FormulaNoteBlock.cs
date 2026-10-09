using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;

namespace FloatingTools.App.Models;

/// <summary>
/// A math formula whose source text is the document content. Rendering, errors,
/// measurements, and editing state are derived or transient and never persisted.
/// </summary>
public sealed partial class FormulaNoteBlock : NoteBlock
{
    public const string LatexSyntax = "latex";

    private string _source = string.Empty;
    private string _syntax = LatexSyntax;

    public string Source
    {
        get => _source;
        set => SetProperty(ref _source, value ?? string.Empty);
    }

    /// <summary>
    /// A string, not an enum: a syntax written by a newer build must still load.
    /// Unknown syntaxes keep their source and display it unrendered.
    /// </summary>
    public string Syntax
    {
        get => _syntax;
        set
        {
            if (SetProperty(ref _syntax, string.IsNullOrWhiteSpace(value) ? LatexSyntax : value.Trim()))
                OnPropertyChanged(nameof(IsLatex));
        }
    }

    [JsonIgnore]
    public bool IsLatex => string.Equals(Syntax, LatexSyntax, StringComparison.OrdinalIgnoreCase);

    [property: JsonIgnore]
    [ObservableProperty]
    private bool _isSelected;

    [property: JsonIgnore]
    [ObservableProperty]
    private bool _isEditing;

    /// <summary>The source being edited; committed to <see cref="Source"/> as one step.</summary>
    [property: JsonIgnore]
    [ObservableProperty]
    private string _sourceDraft = string.Empty;
}
