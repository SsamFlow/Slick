using Microsoft.Win32;
using System.Windows;
using System.Windows.Media;

namespace Slick;

internal static class Theme
{
    private static ResourceDictionary? _darkPalette;

    public static void FollowWindows()
    {
        using var key = Registry.CurrentUser.OpenSubKey(
            @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        SetDark(key?.GetValue("AppsUseLightTheme") is 0);
    }

    public static void SetDark(bool dark)
    {
        var dictionaries = System.Windows.Application.Current.Resources.MergedDictionaries;
        if (dark)
        {
            _darkPalette ??= new ResourceDictionary { Source = new Uri("pack://application:,,,/Theme.Dark.xaml", UriKind.Absolute) };
            if (!dictionaries.Contains(_darkPalette))
                dictionaries.Add(_darkPalette);
        }
        else if (_darkPalette is not null)
        {
            dictionaries.Remove(_darkPalette);
        }
    }

    public static System.Drawing.Color DrawingColor(string key)
    {
        var brush = (SolidColorBrush)System.Windows.Application.Current.FindResource(key);
        var color = brush.Color;
        return System.Drawing.Color.FromArgb(color.A, color.R, color.G, color.B);
    }
}
