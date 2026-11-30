using Avalonia.Markup.Xaml;
using Avalonia.Styling;

namespace AzMud.Mobile;

public partial class MobileStyles : Styles
{
    public MobileStyles() => AvaloniaXamlLoader.Load(this);
}
