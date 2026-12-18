using System.Reflection;
using System.Windows;
using System.Windows.Data;
using System.Windows.Markup;
using FloatingTools.App.Views;

namespace FloatingTools.App.ViewModels;

/// <summary>
/// <c>{vm:SettingsText Name}</c>: a <see cref="SettingsStrings"/> text in the app's language, for the
/// application Settings pages. It follows the Settings view's language
/// (<see cref="SettingsNavigationViewModel.Text"/>) and changes with it; outside that view (a page
/// built alone in a test) it is the English text.
/// </summary>
[MarkupExtensionReturnType(typeof(object))]
public sealed class SettingsTextExtension(string name) : MarkupExtension
{
    public string Name { get; } = name;

    public override object ProvideValue(IServiceProvider serviceProvider)
    {
        var property = typeof(SettingsStrings).GetProperty(Name, BindingFlags.Public | BindingFlags.Instance)
            ?? throw new ArgumentException($"SettingsStrings has no text named {Name}.", nameof(serviceProvider));
        var binding = new Binding($"DataContext.{nameof(SettingsViewModel.Navigation)}.{nameof(SettingsNavigationViewModel.Text)}.{Name}")
        {
            RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(ApplicationSettingsView), 1),
            FallbackValue = property.GetValue(SettingsStrings.English),
            Mode = BindingMode.OneWay,
        };
        return binding.ProvideValue(serviceProvider);
    }
}

/// <summary>A Settings view model whose text follows the app language (its owner hands it the text).</summary>
public interface ISettingsText
{
    void UseText(SettingsStrings text);
}
