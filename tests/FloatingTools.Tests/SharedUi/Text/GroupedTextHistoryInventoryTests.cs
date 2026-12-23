using System.Xml.Linq;

namespace FloatingTools.Tests.SharedUi.Text;

public sealed class GroupedTextHistoryInventoryTests
{
    [Fact]
    public void EveryAppAuthoredEditableTextBoxOptsIntoGroupedHistory()
    {
        var root = FindRepositoryRoot();
        XNamespace wpf = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
        XNamespace history = "clr-namespace:FloatingTools.App.SharedUi.Text";
        var grouped = 0;

        foreach (var path in Directory.EnumerateFiles(
                     Path.Combine(root, "src", "FloatingTools.App"), "*.xaml",
                     SearchOption.AllDirectories)
                 .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                     && !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")))
        {
            var document = XDocument.Load(path);
            foreach (var editor in document.Descendants().Where(IsAuthoredTextBox))
            {
                if ((string?)editor.Attribute(history + "GroupedTextHistory.IsEnabled") == "True")
                {
                    grouped++;
                    continue;
                }

                var style = (string?)editor.Attribute("Style");
                var readOnly = (string?)editor.Attribute("IsReadOnly") == "True"
                    || style is not null && ReadOnlyStyleIsDeclared(document, style, wpf, xaml);
                Assert.True(readOnly,
                    $"Editable TextBox lacks grouped history: {path}: {editor.Attribute(xaml + "Name")}");
            }
        }

        Assert.Equal(27, grouped); // + FT-09: the floating Quick Chat composer's draft box; + the Formula Inspector's source field, the formatting toolbar's link field and font search; N13: the PDF reader's search box; Notes AI: the toolbar's instruction field; N17: the find-in-note box; AI platform: the custom model identifier; Controller: the composer; AI spending: the daily, monthly and per-request limits; Settings: the search box
    }

    private static bool IsAuthoredTextBox(XElement element) =>
        element.Name.LocalName is "TextBox" or "DirectionalTextBox" or "NoteDirectionalTextBox"
        && !element.Ancestors().Any(ancestor => ancestor.Name.LocalName == "ControlTemplate");

    private static bool ReadOnlyStyleIsDeclared(XDocument document, string reference,
        XNamespace wpf, XNamespace xaml)
    {
        if (!reference.StartsWith("{StaticResource ", StringComparison.Ordinal)
            || !reference.EndsWith('}')) return false;
        var key = reference[16..^1];
        var style = document.Descendants(wpf + "Style")
            .FirstOrDefault(element => (string?)element.Attribute(xaml + "Key") == key);
        return style?.Descendants(wpf + "Setter").Any(setter =>
            (string?)setter.Attribute("Property") == "IsReadOnly"
            && (string?)setter.Attribute("Value") == "True") == true;
    }

    private static string FindRepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory);
             directory is not null; directory = directory.Parent)
            if (Directory.Exists(Path.Combine(directory.FullName, "src", "FloatingTools.App")))
                return directory.FullName;
        throw new DirectoryNotFoundException("FloatingTools repository root not found.");
    }
}
