using FloatingTools.App.Notes;

namespace FloatingTools.Tests.Notes;

/// <summary>
/// N4: the rich text editor is the Notes editor; the TextBox editor is an explicit, hidden fallback
/// (FLOATINGTOOLS_NOTES_EDITOR=legacy) kept for one release cycle.
/// </summary>
public sealed class NoteEditorFeaturesTests
{
    [Theory]
    [InlineData(null, NoteTextEditorKind.Rich)]
    [InlineData("", NoteTextEditorKind.Rich)]
    [InlineData("   ", NoteTextEditorKind.Rich)]
    [InlineData("rich", NoteTextEditorKind.Rich)]
    [InlineData("RICH", NoteTextEditorKind.Rich)]
    [InlineData("legacy", NoteTextEditorKind.Legacy)]
    [InlineData("Legacy", NoteTextEditorKind.Legacy)]
    [InlineData("LEGACY", NoteTextEditorKind.Legacy)]
    [InlineData(" legacy ", NoteTextEditorKind.Legacy)]
    [InlineData("textbox", NoteTextEditorKind.Rich)]
    [InlineData("legacyy", NoteTextEditorKind.Rich)]
    [InlineData("0", NoteTextEditorKind.Rich)]
    [InlineData("false", NoteTextEditorKind.Rich)]
    public void EnvironmentValue_OnlyAnExplicitLegacySelectsTheFallback(string? value, NoteTextEditorKind expected) =>
        Assert.Equal(expected, NoteEditorFeatures.ResolveEditor(value));

    [Fact]
    public void TestProcess_RunsTheProductDefault()
    {
        // Every Notes test that does not pin an editor exercises the product path. A developer shell
        // with the fallback switched on would silently move them all to the legacy editor.
        Assert.True(Environment.GetEnvironmentVariable(NoteEditorFeatures.EnvironmentVariable) is null,
            $"Unset {NoteEditorFeatures.EnvironmentVariable} before running the test suite.");
        Assert.Equal(NoteTextEditorKind.Rich, NoteEditorFeatures.DefaultEditor);
        Assert.True(NoteEditorFeatures.DefaultUsesRichTextEditor);
        Assert.True((bool)NoteEditorFeatures.UseRichTextEditorProperty.DefaultMetadata.DefaultValue);
    }

    [Theory]
    [InlineData("legacy", NoteTextEditorKind.Legacy)]
    [InlineData("rich", NoteTextEditorKind.Rich)]
    [InlineData("bogus", NoteTextEditorKind.Rich)]
    public void EnvironmentChanges_AreReadOnRequestRestoredAfterwardsAndNeverReachTheStartupDefault(
        string value, NoteTextEditorKind expected)
    {
        // Initialise the startup default first, so this test can never be what captures a temporary value.
        var startup = NoteEditorFeatures.DefaultEditor;
        var original = Environment.GetEnvironmentVariable(NoteEditorFeatures.EnvironmentVariable);

        using (new EnvironmentVariableScope(NoteEditorFeatures.EnvironmentVariable, value))
        {
            Assert.Equal(expected, NoteEditorFeatures.ReadEnvironment());
            Assert.Equal(startup, NoteEditorFeatures.DefaultEditor);
        }

        Assert.Equal(original, Environment.GetEnvironmentVariable(NoteEditorFeatures.EnvironmentVariable));
        Assert.Equal(NoteEditorFeatures.ResolveEditor(original), NoteEditorFeatures.ReadEnvironment());
        Assert.Equal(startup, NoteEditorFeatures.DefaultEditor);
    }

    /// <summary>Sets a process environment variable and restores its previous value (or absence) on dispose.</summary>
    private sealed class EnvironmentVariableScope : IDisposable
    {
        private readonly string _name;
        private readonly string? _previous;

        public EnvironmentVariableScope(string name, string? value)
        {
            _name = name;
            _previous = Environment.GetEnvironmentVariable(name);
            Environment.SetEnvironmentVariable(name, value);
        }

        public void Dispose() => Environment.SetEnvironmentVariable(_name, _previous);
    }
}
