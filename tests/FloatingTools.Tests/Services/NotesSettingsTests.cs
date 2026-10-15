using System.IO;
using FloatingTools.App.Models;
using FloatingTools.App.Notes.Formatting;
using FloatingTools.App.Services;
using FloatingTools.App.Services.OpenAI;
using FloatingTools.App.ViewModels;
using FloatingTools.Tests.Notes.Formatting;

namespace FloatingTools.Tests.Services;

/// <summary>
/// N7: the Notes formatting defaults as an application setting — stored in settings.json with
/// the other settings, read leniently value by value, changed and reset from the settings
/// view model, which makes each change live at once.
/// </summary>
[Collection(WpfResourceCollection.Name)]
public sealed class NotesSettingsTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"n7-settings-{Guid.NewGuid():N}");

    private string SettingsPath => Path.Combine(_folder, "settings.json");

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    private AppSettings LoadJson(string json)
    {
        Directory.CreateDirectory(_folder);
        File.WriteAllText(SettingsPath, json);
        return new SettingsService(SettingsPath).Load();
    }

    [Fact]
    public void ANewInstall_AndASettingsFileWithoutNotes_StartWithTheBuiltInDefaults()
    {
        Assert.Equal(NoteTextDefaults.BuiltIn, new SettingsService(SettingsPath).Load().Notes.ToDefaults());
        var older = LoadJson("""{ "schemaVersion": 1, "appearance": "Dark" }""");
        Assert.Equal(NoteTextDefaults.BuiltIn, older.Notes.ToDefaults());
        Assert.Equal(AppAppearanceMode.Dark, older.Appearance);
    }

    [Fact]
    public void TheNotesDefaults_RoundTripThroughSettingsJson_NeverThroughNotesJson()
    {
        var service = new SettingsService(SettingsPath);
        var settings = service.Load();
        settings.Notes.Set(new NoteTextDefaults("Georgia", 14, NoteParagraphAlignment.Center));
        Assert.True(service.Save(settings));

        var json = File.ReadAllText(SettingsPath);
        Assert.Contains("\"notes\"", json);
        Assert.Contains("\"defaultFontFamily\": \"Georgia\"", json);
        Assert.Contains("\"defaultFontSize\": 14", json);
        Assert.Contains("\"defaultAlignment\": \"Center\"", json);
        Assert.Equal(new NoteTextDefaults("Georgia", 14, NoteParagraphAlignment.Center), new SettingsService(SettingsPath).Load().Notes.ToDefaults());
        Assert.False(File.Exists(Path.Combine(_folder, "notes.json")));
    }

    [Theory]
    [InlineData("""{ "defaultFontFamily": 42, "defaultFontSize": 14, "defaultAlignment": "Right" }""", "Segoe UI", 14, NoteParagraphAlignment.Right)]
    [InlineData("""{ "defaultFontFamily": "C:\\fonts\\x.ttf", "defaultFontSize": 14 }""", "Segoe UI", 14, NoteParagraphAlignment.Auto)]
    [InlineData("""{ "defaultFontFamily": "Georgia", "defaultFontSize": "big" }""", "Georgia", 11.25, NoteParagraphAlignment.Auto)]
    [InlineData("""{ "defaultFontFamily": "Georgia", "defaultFontSize": 500 }""", "Georgia", 72, NoteParagraphAlignment.Auto)]
    [InlineData("""{ "defaultFontFamily": "Georgia", "defaultFontSize": -3, "defaultAlignment": "Diagonal" }""", "Georgia", 11.25, NoteParagraphAlignment.Auto)]
    [InlineData("""{ "defaultFontFamily": ["x"], "defaultFontSize": { "a": 1 }, "defaultAlignment": 7 }""", "Segoe UI", 11.25, NoteParagraphAlignment.Auto)]
    [InlineData("""null""", "Segoe UI", 11.25, NoteParagraphAlignment.Auto)]
    public void AnUnusableValue_FallsBackOnItsOwn_AndNeverResetsTheOtherSettings(string notes, string family, double points, NoteParagraphAlignment alignment)
    {
        var settings = LoadJson($$"""{ "schemaVersion": 1, "appearance": "Light", "historyLimit": 50, "notes": {{notes}} }""");
        Assert.Equal(new NoteTextDefaults(family, points, alignment), settings.Notes.ToDefaults());
        Assert.Equal(AppAppearanceMode.Light, settings.Appearance);
        Assert.Equal(50, settings.HistoryLimit);
    }

    private static NotesDefaultsViewModel ViewModel(AppSettings settings, IAppSettingsStore store) => new(settings, store);

    private static SettingsViewModel Global(AppSettings settings, IAppSettingsStore store) => new(
        settings, store, new InMemorySecureApiKeyStore(), new TestOpenAiConfigurationProvider(), new NullOpenAiConnectionTester(), _ => { });

    [Fact]
    public void TheNotesAndTheGlobalSettings_ShareOneSettingsFile_NeitherLosesTheOthers() => WpfTestApplication.Run(() =>
    {
        using var scope = new NotesDefaultsScope("Segoe UI", 11.25);
        var service = new SettingsService(SettingsPath);
        var settings = service.Load();
        var notes = ViewModel(settings, service);
        var global = Global(settings, service);

        notes.SelectedFontFamily = "Georgia";
        global.SelectedAppearance = AppAppearanceMode.Light;
        notes.SelectedFontSize = 14;

        var saved = new SettingsService(SettingsPath).Load();
        Assert.Equal(AppAppearanceMode.Light, saved.Appearance);
        Assert.Equal(new NoteTextDefaults("Georgia", 14, NoteParagraphAlignment.Auto), saved.Notes.ToDefaults());
    });

    [Fact]
    public void TheGlobalSettingsPage_HasNoNotesSection()
    {
        var root = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(root, "FloatingTools.sln"))) root = Path.GetDirectoryName(root)!;
        var xaml = File.ReadAllText(Path.Combine(root, "src", "FloatingTools.App", "Views", "ApplicationSettingsView.xaml"));
        Assert.DoesNotContain("Notes", xaml, StringComparison.Ordinal);
    }

    [Fact]
    public void ChangingADefault_SavesIt_MakesItLive_AndResetReturnsTheBuiltInDefaults() => WpfTestApplication.Run(() =>
    {
        using var scope = new NotesDefaultsScope("Segoe UI", 11.25);
        var settings = new AppSettings();
        var store = new InMemoryAppSettingsStore(settings);
        var vm = ViewModel(settings, store);
        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        Assert.True(vm.AreBuiltIn);

        vm.SelectedFontFamily = "Georgia";
        vm.SelectedFontSize = 14;
        vm.SelectedAlignment = NoteParagraphAlignment.Center;

        var expected = new NoteTextDefaults("Georgia", 14, NoteParagraphAlignment.Center);
        Assert.Equal(expected, store.Load().Notes.ToDefaults());
        Assert.Equal(expected, NotesTextDefaults.Shared.Value);
        Assert.Contains(nameof(NotesDefaultsViewModel.SelectedFontFamily), changed);
        Assert.False(vm.AreBuiltIn);

        vm.ResetCommand.Execute(null);
        Assert.Equal(NoteTextDefaults.BuiltIn, store.Load().Notes.ToDefaults());
        Assert.Equal(NoteTextDefaults.BuiltIn, NotesTextDefaults.Shared.Value);
        Assert.True(vm.AreBuiltIn);
        Assert.Equal(("Segoe UI", 11.25, NoteParagraphAlignment.Auto), (vm.SelectedFontFamily, vm.SelectedFontSize, vm.SelectedAlignment));
    });

    [Fact]
    public void UnusableChoices_AreNormalized_AndAFailedSaveChangesNothing() => WpfTestApplication.Run(() =>
    {
        using var scope = new NotesDefaultsScope("Segoe UI", 11.25);
        var settings = new AppSettings();
        var vm = ViewModel(settings, new InMemoryAppSettingsStore(settings));
        vm.SelectedFontSize = 300;
        Assert.Equal(72, vm.SelectedFontSize);
        vm.SelectedFontFamily = "C:/x.ttf";
        Assert.Equal("Segoe UI", vm.SelectedFontFamily);

        var failing = ViewModel(new AppSettings(), new FailingStore());
        failing.SelectedFontFamily = "Georgia";
        Assert.Equal("Segoe UI", failing.SelectedFontFamily);
        Assert.Equal("Could not save settings.", failing.ErrorMessage);
        Assert.Equal(72, NotesTextDefaults.Shared.Value.Points); // the failed change never went live
        Assert.Equal("Segoe UI", NotesTextDefaults.Shared.Value.FontFamily);
    });

    [Fact]
    public void TheChoices_HoldTheCurrentValues_EvenAFontThatIsNotInstalled_AndACustomSize()
    {
        var settings = new AppSettings();
        settings.Notes.Set(new NoteTextDefaults("Not An Installed Font", 13.25, NoteParagraphAlignment.Left));
        var vm = ViewModel(settings, new InMemoryAppSettingsStore(settings));
        Assert.Equal("Not An Installed Font", vm.FontChoices[0]);
        Assert.Contains("Arial", vm.FontChoices);
        Assert.Contains(vm.FontSizeChoices, choice => choice.Points == 13.25);
        Assert.Contains(vm.FontSizeChoices, choice => choice.Points == 11.25 && choice.DisplayName == "11.25 pt (built-in)");
        Assert.Equal([NoteParagraphAlignment.Auto, NoteParagraphAlignment.Left, NoteParagraphAlignment.Center, NoteParagraphAlignment.Right],
            vm.AlignmentChoices.Select(choice => choice.Value));
    }

    private sealed class FailingStore : IAppSettingsStore
    {
        public AppSettings Load() => new();
        public bool Save(AppSettings settings) => false;
    }
}
