using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Styling;

namespace DbComparer.App.Views;

/// <summary>Avalonia başlık çubuğunu yalnızca Windows 11'de koyulaştırır; Windows 10'da bunu biz isteriz.</summary>
static partial class TitleBar
{
    const int UseImmersiveDarkMode = 20; // Windows 10 2004+

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmSetWindowAttribute(nint window, int attribute, in int value, int size);

    /// <summary>Pencere gösterilmeden önce çağrılır; Windows 10 açık pencerenin başlığını hemen yeniden çizmez.</summary>
    public static Window FollowTheme(Window w)
    {
        if (!OperatingSystem.IsWindows()) return w;
        void Apply()
        {
            // Desteklemeyen sürümde hata kodu döner; başlık açık renkte kalır.
            if (w.TryGetPlatformHandle() is { HandleDescriptor: "HWND" } h)
                _ = DwmSetWindowAttribute(h.Handle, UseImmersiveDarkMode, Application.Current!.ActualThemeVariant == ThemeVariant.Dark ? 1 : 0, sizeof(int));
        }
        Apply();
        w.ActualThemeVariantChanged += (_, _) => Apply();
        return w;
    }
}
