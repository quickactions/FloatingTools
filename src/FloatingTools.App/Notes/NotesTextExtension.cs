using System.Reflection;
using System.Windows.Data;
using System.Windows.Markup;

namespace FloatingTools.App.Notes;

/// <summary>
/// <c>{notes:NotesText Name}</c>: a <see cref="NotesStrings"/> text in the app's language, for the
/// Notes interface. It is bound to <see cref="NotesTextSource"/>, so it follows a language change and
/// works in menus, popups and adorners that are outside the view's tree.
/// </summary>
[MarkupExtensionReturnType(typeof(object))]
public sealed class NotesTextExtension(string name) : MarkupExtension
{
    public string Name { get; } = name;

    public override object ProvideValue(IServiceProvider serviceProvider)
    {
        var property = typeof(NotesStrings).GetProperty(Name, BindingFlags.Public | BindingFlags.Instance)
            ?? throw new ArgumentException($"NotesStrings has no text named {Name}.", nameof(serviceProvider));
        var binding = new Binding($"{nameof(NotesTextSource.Text)}.{Name}")
        {
            Source = NotesTextSource.Instance,
            FallbackValue = property.GetValue(NotesStrings.English),
            Mode = BindingMode.OneWay,
        };
        return binding.ProvideValue(serviceProvider);
    }
}
