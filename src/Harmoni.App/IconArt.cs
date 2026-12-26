using System.Windows.Media;
using Harmoni.Core;

namespace Harmoni.App;

/// <summary>Line drawings (24x24) for the profile icons.</summary>
public static class IconArt
{
    private const string Band = "M4,17 V12 A8,8 0 0 1 20,12 V17 M4,13 H7.5 V19 H5.5 A1.5,1.5 0 0 1 4,17.5 Z M20,13 H16.5 V19 H18.5 A1.5,1.5 0 0 0 20,17.5 Z";

    public static Geometry For(ProfileIcon icon) => Geometry.Parse(icon switch
    {
        ProfileIcon.Headphones => Band,
        ProfileIcon.Headset => Band + " M18.5,19 C18.5,21.5 16,22 13.5,22 M10.5,22 A1.5,1 0 1 0 13.5,22 A1.5,1 0 1 0 10.5,22",
        _ => "M6,2 H18 V22 H6 Z M10.5,6.5 A1.5,1.5 0 1 0 13.5,6.5 A1.5,1.5 0 1 0 10.5,6.5 M8.5,15 A3.5,3.5 0 1 0 15.5,15 A3.5,3.5 0 1 0 8.5,15"
    });
}
