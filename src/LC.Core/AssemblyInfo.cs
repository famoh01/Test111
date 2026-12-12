using System.Windows;

// WPF resolves a custom control's default style (FantasyButton.DefaultStyleKey) by looking in
// Themes/Generic.xaml of the assembly named by ThemeInfo. Without this attribute the lookup fails
// silently and the control renders with no template at all - which is exactly what happened:
// the button plates drew (OnRender) but every caption disappeared because no ContentPresenter
// existed in the visual tree.
[assembly: ThemeInfo(ResourceDictionaryLocation.None, ResourceDictionaryLocation.SourceAssembly)]
