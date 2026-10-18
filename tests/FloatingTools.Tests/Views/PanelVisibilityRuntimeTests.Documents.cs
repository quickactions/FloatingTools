using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using FloatingTools.App.Models;
using FloatingTools.App.Views;

namespace FloatingTools.Tests.Views;

public sealed partial class PanelVisibilityRuntimeTests
{
    /// <summary>
    /// N9, in the real panel — docked at the side or the top, Standard or Large: a document
    /// card stays compact (it never stretches across a wide Large panel), inside the Notes
    /// area, with its name trimmed and Open externally visible. (No file here: the card shows
    /// its unavailable state, which has the same layout.)
    /// </summary>
    [Theory]
    [InlineData(DockSide.Right, PanelSizePreset.Standard)]
    [InlineData(DockSide.Right, PanelSizePreset.Large)]
    [InlineData(DockSide.Top, PanelSizePreset.Standard)]
    [InlineData(DockSide.Top, PanelSizePreset.Large)]
    public void ADocumentCard_InTheRealPanel_FitsEveryDockAndSize(DockSide side, PanelSizePreset size)
        => WpfTestApplication.Run(() =>
        {
            var harness = CreateDockHarness(side, ToolId.Translation);
            using var _ = harness;
            harness.Panel.Reveal.AnimationsEnabled = () => false;
            harness.ViewModel.SelectToolCommand.Execute(ToolId.Notes);
            DrainDispatcher();
            if (harness.Settings.ActiveToolPanelSize != size)
                ((Button)harness.Panel.FindName("PanelSizeButton")).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            var notes = harness.Fixture.Notes;
            var document = new DocumentNoteBlock
            {
                AssetFileName = $"{Guid.NewGuid():N}.pdf",
                FileName = "A long lecture title that keeps going and going — Discrete Probability, part 3.pdf",
                Size = 2_400_000
            };
            notes.ActiveNote!.Blocks.Insert(0, document);
            Settle(harness);
            Assert.Equal(size, harness.Settings.ActiveToolPanelSize);

            var view = RichDescendants(harness.Panel).OfType<NotesToolView>().Single();
            var card = RichDescendants(view).OfType<Border>().Single(border => border.Name == "DocumentCard");
            var name = RichDescendants(card).OfType<TextBlock>().Single(text => text.Name == "DocumentName");
            var open = RichDescendants(card).OfType<Button>().Single(button => button.Name == "DocumentOpenButton");
            var bounds = card.TransformToAncestor(view).TransformBounds(new Rect(card.RenderSize));

            Assert.True(card.ActualWidth <= 460.5, $"{side}/{size}: {card.ActualWidth}");
            Assert.True(bounds.Left >= -0.5 && bounds.Right <= view.ActualWidth + 0.5, $"{side}/{size}: {bounds} in {view.ActualWidth}");
            Assert.True(name.ActualWidth > 40 && name.ActualWidth < card.ActualWidth, $"{side}/{size}: name {name.ActualWidth}");
            Assert.True(open.ActualWidth > 40 && open.IsVisible, $"{side}/{size}: Open externally");
        });
}
