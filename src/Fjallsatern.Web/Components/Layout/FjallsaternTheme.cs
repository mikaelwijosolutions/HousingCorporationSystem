using MudBlazor;

namespace Fjallsatern.Web.Components.Layout;

/// <summary>
/// The app's look: forest green from the fells, a warm sunset amber accent (both from the lynx logo
/// and the photos on fjallsatern.se), light neutral surfaces and the Inter typeface (wwwroot/fonts).
/// Colours used in plain CSS live as custom properties in wwwroot/app.css; keep them in step.
/// </summary>
public static class FjallsaternTheme
{
    private static readonly string[] FontFamily = ["Inter", "Segoe UI", "Roboto", "Helvetica Neue", "Arial", "sans-serif"];

    public static readonly MudTheme Theme = new()
    {
        PaletteLight = new PaletteLight
        {
            Primary = "#1F4D3F",
            PrimaryDarken = "#163A2F",
            PrimaryLighten = "#2F6B58",
            Secondary = "#C97A2B",
            Tertiary = "#3B7C9E",
            Info = "#3B7C9E",
            Success = "#3D7A4E",
            Warning = "#C97A2B",
            Background = "#F5F6F3",
            Surface = "#FFFFFF",
            AppbarBackground = "#FFFFFFEB",
            AppbarText = "#1C2A25",
            DrawerBackground = "#FFFFFF",
            DrawerText = "#33423C",
            DrawerIcon = "#5B6F67",
            TextPrimary = "#1C2A25",
            TextSecondary = "#5B6B65",
            ActionDefault = "#5B6B65",
            LinesDefault = "#E3E7E2",
            TableLines = "#E9ECE8",
            TableHover = "#F2F5F1",
            TableStriped = "#FAFBF9",
            Divider = "#E3E7E2",
        },
        LayoutProperties = new LayoutProperties
        {
            DefaultBorderRadius = "10px",
            DrawerWidthLeft = "264px",
            AppbarHeight = "60px",
        },
        Typography = new Typography
        {
            Default = new DefaultTypography { FontFamily = FontFamily },
            H1 = new H1Typography { FontFamily = FontFamily },
            H2 = new H2Typography { FontFamily = FontFamily },
            H3 = new H3Typography { FontFamily = FontFamily },
            H4 = new H4Typography { FontFamily = FontFamily, LetterSpacing = "-0.02em" },
            H5 = new H5Typography { FontFamily = FontFamily, LetterSpacing = "-0.01em" },
            H6 = new H6Typography { FontFamily = FontFamily },
            Subtitle1 = new Subtitle1Typography { FontFamily = FontFamily },
            Subtitle2 = new Subtitle2Typography { FontFamily = FontFamily },
            Body1 = new Body1Typography { FontFamily = FontFamily },
            Body2 = new Body2Typography { FontFamily = FontFamily },
            Button = new ButtonTypography { FontFamily = FontFamily, TextTransform = "none", LetterSpacing = "0" },
            Caption = new CaptionTypography { FontFamily = FontFamily },
            Overline = new OverlineTypography { FontFamily = FontFamily },
        },
    };
}
