using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;

namespace W11DI.Gui
{
    /// <summary>W11PPI's light and dark palettes (Deploy\Wizard\Theme.ps1), plus W11DI's warn and ok colours.</summary>
    public static class ThemeManager
    {
        private static readonly Dictionary<string, string> Light = new Dictionary<string, string>
        {
            { "BgBrush", "#F3F4F6" }, { "CardBrush", "#FFFFFF" }, { "TextBrush", "#111827" }, { "MutedBrush", "#6B7280" },
            { "LineBrush", "#E5E7EB" }, { "LineStrongBrush", "#C9CDD3" }, { "InputBrush", "#FFFFFF" }, { "ButtonBrush", "#F3F4F6" },
            { "AccentBrush", "#2563EB" }, { "AccentSoftBrush", "#DBEAFE" }, { "AccentTextBrush", "#1D4ED8" }, { "DangerBrush", "#B91C1C" },
            { "OnAccentBrush", "#FFFFFF" },
            { "WarnBrush", "#92400E" }, { "WarnSoftBrush", "#FEF3C7" }, { "OkBrush", "#166534" }, { "OkSoftBrush", "#DCFCE7" },
        };

        private static readonly Dictionary<string, string> Dark = new Dictionary<string, string>
        {
            { "BgBrush", "#0F1115" }, { "CardBrush", "#1A1D24" }, { "TextBrush", "#E5E7EB" }, { "MutedBrush", "#9CA3AF" },
            { "LineBrush", "#2A2E37" }, { "LineStrongBrush", "#3F4552" }, { "InputBrush", "#12141A" }, { "ButtonBrush", "#272B34" },
            { "AccentBrush", "#3B82F6" }, { "AccentSoftBrush", "#1E3A5F" }, { "AccentTextBrush", "#93C5FD" }, { "DangerBrush", "#F87171" },
            { "OnAccentBrush", "#FFFFFF" },
            { "WarnBrush", "#FCD34D" }, { "WarnSoftBrush", "#422006" }, { "OkBrush", "#86EFAC" }, { "OkSoftBrush", "#14532D" },
        };

        public static bool IsDark { get; private set; }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        public static bool SystemPrefersDark()
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    object v = k == null ? null : k.GetValue("AppsUseLightTheme");
                    return v is int && (int)v == 0;
                }
            }
            catch (Exception) { return false; }
        }

        public static void Apply(bool dark, Window window)
        {
            var palette = dark ? Dark : Light;
            var dict = Application.Current.Resources.MergedDictionaries[0];
            foreach (var kv in palette)
                dict[kv.Key] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(kv.Value));
            IsDark = dark;
            SetTitleBar(window, dark);
        }

        /// <summary>Dark title bar on Windows 10 1809+ and 11 (attribute 20). Does nothing before the window has a handle.</summary>
        public static void SetTitleBar(Window window, bool dark)
        {
            if (window == null) return;
            IntPtr h = new WindowInteropHelper(window).Handle;
            if (h == IntPtr.Zero) return;
            int v = dark ? 1 : 0;
            DwmSetWindowAttribute(h, 20, ref v, 4);
        }
    }
}
