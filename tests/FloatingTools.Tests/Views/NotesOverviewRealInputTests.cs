using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using FloatingTools.App.Controls.NoteRichText;
using FloatingTools.App.Models;
using FloatingTools.App.Notes.Formatting;
using FloatingTools.App.Services;
using FloatingTools.App.SharedUi.Controls;
using FloatingTools.App.ViewModels;
using FloatingTools.App.Views;
using FloatingTools.Tests.Controls.NoteRichText;
using FloatingTools.Tests.Notes.Formatting;
using Xunit.Abstractions;
using Key = FloatingTools.Tests.Controls.NoteRichText.NoteRichTextRealInputTests.Key;

namespace FloatingTools.Tests.Views;

/// <summary>
/// N7C with real OS input, end to end: the overview's Settings row opens the Settings page;
/// its font list stays open while the pointer glides over and wheels through it, and a click
/// chooses a font; Back returns to the overview with its search and scroll; a mixed
/// Hebrew/English list keeps its date and ⋯ columns; then the automatic title through typing,
/// a rename, edits and clearing the rename. Opt-in: FLOATINGTOOLS_REAL_INPUT=1 (input only
/// while the test window is in front; nothing outside it is recorded).
/// </summary>
[Collection(WpfResourceCollection.Name)]
public sealed class NotesOverviewRealInputTests(ITestOutputHelper output)
{
    private static readonly string[] MixedTitles =
        ["תוספות ותיקונים נוספים", "Time Dilation", "10/09 באגים", "AGENTBRIDGE שיפורים ופיצ'רים", "123 בדיקה test"];

    [Fact]
    public void RealMouseAndKeyboard_SettingsPage_BackToTheSameOverview_ThenTheTitleLifecycle()
    {
        if (Environment.GetEnvironmentVariable("FLOATINGTOOLS_REAL_INPUT") != "1")
        {
            output.WriteLine("Skipped: set FLOATINGTOOLS_REAL_INPUT=1 to drive real OS input.");
            return;
        }

        WpfTestApplication.Run(() =>
        {
            using var scope = new NotesDefaultsScope("Segoe UI", 11.25);
            var note = new NoteDocument
            {
                Id = Guid.NewGuid(),
                Title = "stale stored title",
                UpdatedAt = DateTimeOffset.Now,
                Blocks = new ObservableCollection<NoteBlock>([new TextNoteBlock { Text = "Start\nsecond line" }])
            };
            NoteDocument Other(string title, int index) => new()
            {
                Id = Guid.NewGuid(),
                Title = title,
                HasManualTitle = true,
                UpdatedAt = DateTimeOffset.Now.AddHours(-index - 1),
                Blocks = new ObservableCollection<NoteBlock>([new TextNoteBlock { Text = $"body {index}" }])
            };
            var others = MixedTitles.Select(Other).Concat(Enumerable.Range(1, 24).Select(index => Other($"Other note {index}", index + 10)));
            var vm = new NotesToolViewModel(new Store(new NotesStorageState { Notes = [note, .. others], LastOpenedNoteId = note.Id }), TimeSpan.FromHours(1));
            vm.InitializeAsync().GetAwaiter().GetResult();
            var view = new NotesToolView { DataContext = vm };
            var window = new Window { Content = view, Width = 360, Height = 540, Left = 120, Top = 80,
                WindowStyle = WindowStyle.None, ShowInTaskbar = false, Topmost = true };
            var run = new NoteRichTextRealInputTests.Run(window, output);
            T Named<T>(string name) where T : class => (T)view.FindName(name);
            try
            {
                window.Show();
                run.Pump(500);
                Assert.True(run.EnsureForeground(), "the test window could not take the foreground");
                run.Check("an automatic title is derived again on load", note.Title == "Start", note.Title);
                var header = Descendants(view).OfType<ToolHeaderControl>().First();
                var list = Named<ScrollViewer>("NotesListScrollViewer");

                // 1. Open the overview; search and scroll it, so Back has something to keep.
                run.ClickElement(header);
                run.Check("1. the header opens the overview", vm.IsMenuOpen, vm.IsMenuOpen);
                run.ClickElement(Named<TextBox>("NotesSearchTextBox"));
                run.Type("note");
                run.Wheel(list, -120);
                run.Wheel(list, -120);
                var (searched, offset) = (vm.SearchQuery, list.VerticalOffset);
                run.Check("1b. the list is searched and scrolled", searched == "note" && offset > 0, $"'{searched}' @ {offset}");

                // 2–3. The Settings row opens the Settings page in the overview's place.
                run.ClickElement(Named<Button>("NotesSettingsButton"));
                run.Check("2–3. the Settings page replaces the overview", vm.IsSettingsPage && !vm.IsMenuOpen
                    && Named<FrameworkElement>("NotesSettingsPage").IsVisible && !list.IsVisible, $"{vm.IsSettingsPage}/{vm.IsMenuOpen}");

                // 4–8. The font list: open, glide over its items, wheel, choose; it closes and applies.
                var font = Named<ComboBox>("NotesDefaultFontComboBox");
                run.ClickElement(font);
                run.Check("4. the font list opens", font.IsDropDownOpen, font.IsDropDownOpen);
                var fonts = DropDownList(font);
                var shown = VisibleItems(font, fonts).Count();
                run.Check("4b. about five fonts are shown at once", shown is >= 4 and <= 5, shown);
                run.Glide((FrameworkElement?)VisibleItems(font, fonts).LastOrDefault() ?? font);
                run.Check("5. gliding over the items keeps the list open", font.IsDropDownOpen, font.IsDropDownOpen);
                var before = fonts?.VerticalOffset ?? 0;
                if (fonts is not null) run.Wheel(fonts, -120);
                run.Check("6. one wheel notch scrolls the list gradually (less than a row), and it stays open", font.IsDropDownOpen && fonts?.VerticalOffset > before && fonts!.VerticalOffset - before < 28, $"{before} -> {fonts?.VerticalOffset}");
                var choice = VisibleItems(font, fonts).Skip(1).FirstOrDefault();
                var chosen = choice?.Content as string;
                if (choice is not null)
                {
                    run.Glide(choice);
                    run.ClickElement(choice);
                }

                run.Check("7–8. a click chooses the font, the list closes, it applies at once", chosen is not null
                    && NotesTextDefaults.Shared.Value.FontFamily == chosen && !font.IsDropDownOpen && vm.IsSettingsPage,
                    $"{chosen} / {NotesTextDefaults.Shared.Value.FontFamily}");

                // 8b. Default alignment Center, with the mouse.
                var alignment = Named<ComboBox>("NotesDefaultAlignmentComboBox");
                run.ClickElement(alignment);
                var center = alignment.ItemContainerGenerator.ContainerFromItem(
                    vm.Defaults.AlignmentChoices.First(item => item.Value == NoteParagraphAlignment.Center)) as ComboBoxItem;
                if (center is not null)
                {
                    run.Glide(center);
                    run.ClickElement(center);
                }

                run.Check("8b. Center chosen with the mouse", NotesTextDefaults.Shared.Alignment == NoteParagraphAlignment.Center && !alignment.IsDropDownOpen,
                    NotesTextDefaults.Shared.Alignment);

                // 9–10. Back: the note itself (N7D), centred; the overview keeps its search and scroll.
                run.ClickElement((Button)Named<SettingsPageShell>("NotesSettingsShell").Template.FindName("BackButton", Named<SettingsPageShell>("NotesSettingsShell")));
                run.Check("9. Back returns to the note, not the overview", !vm.IsMenuOpen && !vm.IsSettingsPage
                    && ReferenceEquals(vm.ActiveNote, note), $"{vm.IsMenuOpen}/{vm.IsSettingsPage}");
                var noteEditor = Descendants(view).OfType<NoteRichTextEditor>().First();
                var line = noteEditor.Document.Blocks.OfType<System.Windows.Documents.Paragraph>().First();
                var (start, end) = (line.ContentStart.GetCharacterRect(System.Windows.Documents.LogicalDirection.Forward).X,
                    line.ContentEnd.GetCharacterRect(System.Windows.Documents.LogicalDirection.Backward).X);
                var middle = (start + end) / 2 / noteEditor.ActualWidth;
                run.Check("9b. the note's text is visibly centred", Math.Abs(middle - 0.5) < 0.05, middle);
                run.ClickElement(header);
                run.Check("10. the overview kept its search and scroll", vm.IsMenuOpen && vm.SearchQuery == searched && Math.Abs(list.VerticalOffset - offset) < 1,
                    $"'{vm.SearchQuery}' @ {list.VerticalOffset}");

                // 11. The mixed list: one date column and one ⋯ column, whatever the title's language.
                run.ClickElement(Named<TextBox>("NotesSearchTextBox"));
                run.Chord(Key.Control, Key.A);
                run.Chord(Key.Back);
                list.ScrollToTop();
                run.Pump(200);
                var rows = Descendants(list).OfType<Button>().Where(button => button.Name == "NoteRowButton"
                    && button.DataContext is NoteDocument row && (MixedTitles.Contains(row.Title) || ReferenceEquals(row, note))).ToList();
                double Left(FrameworkElement element) => element.TransformToAncestor(window).Transform(new Point()).X;
                var dateEdges = rows.Select(row => Math.Round(Left(Descendants(row).OfType<TextBlock>().Single(text => text.Name == "NoteRowModified")), 1)).Distinct().Count();
                var menuEdges = Descendants(list).OfType<Button>().Where(button => button.Name == "NoteActionsButton" && button.IsVisible)
                    .Select(button => Math.Round(Left(button), 1)).Distinct().Count();
                run.Check("11. mixed Hebrew/English rows keep one date column and one ⋯ column", rows.Count == MixedTitles.Length + 1
                    && dateEdges == 1 && menuEdges == 1, $"{rows.Count} rows, {dateEdges} date edges, {menuEdges} menu edges");
                run.ClickElement(header);

                // 12. The title lifecycle: typing, rename, edits, clearing the rename.
                var editor = Descendants(view).OfType<NoteRichTextEditor>().First();
                run.ClickAt(editor, editor.Document.ContentStart.GetInsertionPosition(System.Windows.Documents.LogicalDirection.Forward));
                run.Type("Weekend plan ");
                run.Check("12a. the first line is the title, live", vm.ActiveTitle == "Weekend plan Start" && !note.HasManualTitle, vm.ActiveTitle);
                Rename(run, view, vm, header, note, "Trip");
                run.Check("12b. a rename makes a manual title", vm.ActiveTitle == "Trip" && note.HasManualTitle, vm.ActiveTitle);
                run.ClickAt(editor, editor.Document.ContentStart.GetInsertionPosition(System.Windows.Documents.LogicalDirection.Forward));
                run.Type("New ");
                run.Check("12c. edits keep the manual title", vm.ActiveTitle == "Trip" && note.HasManualTitle, vm.ActiveTitle);
                Rename(run, view, vm, header, note, null);
                run.Check("12d. a cleared rename returns to the automatic title", vm.ActiveTitle == "New Weekend plan Start" && !note.HasManualTitle, vm.ActiveTitle);
                run.ClickAt(editor, editor.Document.ContentStart.GetInsertionPosition(System.Windows.Documents.LogicalDirection.Forward));
                run.Type("A ");
                run.Check("12e. the automatic title follows typing again", vm.ActiveTitle == "A New Weekend plan Start", vm.ActiveTitle);
            }
            finally
            {
                window.Close();
            }

            output.WriteLine(string.Join(Environment.NewLine, run.Results));
            Assert.False(run.Aborted, "real input stopped: " + string.Join("; ", run.Results.Where(line => line.StartsWith("ABORTED", StringComparison.Ordinal))));
            Assert.DoesNotContain(run.Results, line => line.StartsWith("FAIL", StringComparison.Ordinal));
        }, TimeSpan.FromSeconds(120));
    }

    /// <summary>
    /// N7E, the user's video: in a panel short enough that the Settings page itself scrolls,
    /// the real mouse wheel over the open font list scrolls the list — several notches, both
    /// ways — and the list stays open; the page under it does not move.
    /// </summary>
    [Fact]
    public void RealWheel_OverTheOpenFontList_OnAScrollingSettingsPage_KeepsItOpen()
    {
        if (Environment.GetEnvironmentVariable("FLOATINGTOOLS_REAL_INPUT") != "1")
        {
            output.WriteLine("Skipped: set FLOATINGTOOLS_REAL_INPUT=1 to drive real OS input.");
            return;
        }

        WpfTestApplication.Run(() =>
        {
            using var scope = new NotesDefaultsScope("Segoe UI", 11.25);
            var note = new NoteDocument { Id = Guid.NewGuid(), Title = "t", HasManualTitle = true,
                Blocks = new ObservableCollection<NoteBlock>([new TextNoteBlock { Text = "text" }]) };
            var vm = new NotesToolViewModel(new Store(new NotesStorageState { Notes = [note], LastOpenedNoteId = note.Id }), TimeSpan.FromHours(1));
            vm.InitializeAsync().GetAwaiter().GetResult();
            var view = new NotesToolView { DataContext = vm };
            var window = new Window { Content = view, Width = 300, Height = 250, Left = 120, Top = 80,
                WindowStyle = WindowStyle.None, ShowInTaskbar = false, Topmost = true };
            var run = new NoteRichTextRealInputTests.Run(window, output);
            try
            {
                window.Show();
                run.Pump(500);
                Assert.True(run.EnsureForeground(), "the test window could not take the foreground");
                vm.IsMenuOpen = true;
                vm.OpenSettingsCommand.Execute(null);
                run.Pump(300);
                var shell = (SettingsPageShell)view.FindName("NotesSettingsShell");
                var page = (ScrollViewer)shell.Template.FindName("BodyScrollViewer", shell);
                run.Check("the Settings page itself scrolls here", page.ScrollableHeight > 0, page.ScrollableHeight);

                var font = (ComboBox)view.FindName("NotesDefaultFontComboBox");
                run.ClickElement(font);
                var fonts = DropDownList(font);
                run.Check("the font list opens", font.IsDropDownOpen && fonts is not null, font.IsDropDownOpen);
                if (fonts is not null)
                {
                    var (start, pageStart) = (fonts.VerticalOffset, page.VerticalOffset);
                    for (var notch = 0; notch < 4; notch++) run.Wheel(fonts, -120);
                    run.Check("four real notches scroll the list, which stays open", font.IsDropDownOpen && fonts.VerticalOffset > start + 40,
                        $"{start} -> {fonts.VerticalOffset}, open={font.IsDropDownOpen}");
                    var down = fonts.VerticalOffset;
                    for (var notch = 0; notch < 2; notch++) run.Wheel(fonts, 120);
                    run.Check("back up: still open", font.IsDropDownOpen && fonts.VerticalOffset < down, $"{down} -> {fonts.VerticalOffset}");
                    run.Check("the page under the list never moved", Math.Abs(page.VerticalOffset - pageStart) < 0.5, page.VerticalOffset);
                }
            }
            finally
            {
                window.Close();
            }

            output.WriteLine(string.Join(Environment.NewLine, run.Results));
            Assert.False(run.Aborted, "real input stopped: " + string.Join("; ", run.Results.Where(line => line.StartsWith("ABORTED", StringComparison.Ordinal))));
            Assert.DoesNotContain(run.Results, line => line.StartsWith("FAIL", StringComparison.Ordinal));
        }, TimeSpan.FromSeconds(60));
    }

    /// <summary>Opens the overview, the note's ⋯ menu, Rename; types the name (null: clears it); Enter; closes the overview.</summary>
    private static void Rename(NoteRichTextRealInputTests.Run run, NotesToolView view, NotesToolViewModel vm, FrameworkElement header, NoteDocument note, string? name)
    {
        if (!vm.IsMenuOpen) run.ClickElement(header);
        var actions = Descendants(view).OfType<Button>().FirstOrDefault(button => button.Name == "NoteActionsButton" && ReferenceEquals(button.DataContext, note));
        if (actions is null) { run.Check("the note's ⋯ button is in the list", false, null); return; }
        actions.BringIntoView();
        run.Pump(150);
        run.ClickElement(actions);
        var rename = actions.ContextMenu?.Items.OfType<MenuItem>().FirstOrDefault(item => Equals(item.Header, "Rename"));
        if (rename is null || !actions.ContextMenu!.IsOpen) { run.Check("the ⋯ menu opens", false, actions.ContextMenu?.IsOpen); return; }
        run.ClickElement(rename);
        run.Check("rename starts on the note", note.IsRenaming, note.IsRenaming);
        run.Chord(Key.Control, Key.A);
        if (name is null) run.Chord(Key.Back);
        else run.Type(name);
        run.Chord(Key.Enter);
        if (vm.IsMenuOpen) run.ClickElement(header);
    }

    private static ScrollViewer? DropDownList(ComboBox combo) =>
        combo.Template.FindName("PART_Popup", combo) is Popup { Child: { } child } ? Descendants(child).OfType<ScrollViewer>().FirstOrDefault() : null;

    /// <summary>The dropdown's item containers now wholly inside its visible list.</summary>
    private static IEnumerable<ComboBoxItem> VisibleItems(ComboBox combo, ScrollViewer? list)
    {
        if (list is null) yield break;
        var viewport = new Rect(0, 0, list.ViewportWidth, list.ViewportHeight);
        for (var index = 0; index < combo.Items.Count; index++)
        {
            if (combo.ItemContainerGenerator.ContainerFromIndex(index) is not ComboBoxItem { IsVisible: true } item) continue;
            var bounds = item.TransformToAncestor(list).TransformBounds(new Rect(item.RenderSize));
            bounds.Inflate(-0.5, -0.5);
            if (viewport.Contains(bounds)) yield return item;
        }
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }

    private sealed class Store(NotesStorageState state) : INotesStore
    {
        public Task<NotesStorageState> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(state);
        public Task SaveAsync(NotesStorageState state, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
