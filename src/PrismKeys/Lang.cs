using System.ComponentModel;
using System.Globalization;
using System.Windows.Data;
using System.Windows.Markup;

namespace PrismKeys;

/// <summary>The app's language: English unless the user picks Romanian. Both texts sit side by side wherever one is shown.</summary>
public sealed class Lang : INotifyPropertyChanged
{
    public static Lang Current { get; } = new();

    bool romanian;
    public bool Romanian
    {
        get => romanian;
        set
        {
            if (romanian == value) return;
            romanian = value;
            PropertyChanged?.Invoke(this, new(nameof(Romanian)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public static string T(string en, string ro) => Current.Romanian ? ro : en;
}

/// <summary>{local:Tr 'English', 'Română'} in XAML; follows the language while the window is open.</summary>
[MarkupExtensionReturnType(typeof(object))]
public sealed class Tr : MarkupExtension, IValueConverter
{
    readonly string en, ro;

    public Tr(string en, string ro) => (this.en, this.ro) = (en, ro);

    public override object ProvideValue(IServiceProvider services) =>
        new Binding(nameof(Lang.Romanian)) { Source = Lang.Current, Mode = BindingMode.OneWay, Converter = this }.ProvideValue(services);

    public object Convert(object value, Type target, object parameter, CultureInfo culture) => value is true ? ro : en;
    public object ConvertBack(object value, Type target, object parameter, CultureInfo culture) => throw new NotSupportedException();
}
