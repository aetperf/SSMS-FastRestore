using Microsoft.VisualStudio.PlatformUI;

namespace FastRestore.UI;

/// <summary>
/// The vivid blue of the page: the button that goes on ("Restore to Database...", "Restore"), the badges, the database
/// icon; <c>{DynamicResource {x:Static local:Accent.Background}}</c>. Not the default button of the theme: it is grey
/// (#ECECF0, a blue border only) in the SSMS 22 light theme and in every SSMS 20 theme. SystemHighlight is the Windows
/// selection color in every theme of both (no theme overrides it): the blue of the selected row, white text on it.
/// </summary>
public static class Accent
{
    public static object Background => EnvironmentColors.SystemHighlightBrushKey;

    public static object Text => EnvironmentColors.SystemHighlightTextBrushKey;

    public static object Border => EnvironmentColors.SystemHighlightBrushKey;
}
