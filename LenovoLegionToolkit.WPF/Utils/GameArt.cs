using System;
using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LenovoLegionToolkit.Lib.GameLibrary;
using LenovoLegionToolkit.Lib.Utils;

namespace LenovoLegionToolkit.WPF.Utils;

/// <summary>
/// A game's picture for the Game Center: the cover the launcher keeps on this laptop (Steam's cache), else the icon in
/// its .exe. Read from files only (nothing is downloaded, the game isn't started) and frozen, so it can be made off the
/// UI thread. Null when there's neither.
/// </summary>
public static class GameArt
{
    public static ImageSource? Load(GameCenterGame game, int decodeWidth)
    {
        try
        {
            if (game.ArtPath is { } art && File.Exists(art))
            {
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.UriSource = new Uri(art);
                bitmap.CacheOption = BitmapCacheOption.OnLoad;   // the file isn't kept open
                bitmap.DecodePixelWidth = decodeWidth;
                bitmap.EndInit();
                bitmap.Freeze();
                return bitmap;
            }

            if (game.ExePath is { } exe && File.Exists(exe))
            {
                using var icon = System.Drawing.Icon.ExtractAssociatedIcon(exe);
                if (icon is null)
                    return null;

                var source = Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                source.Freeze();
                return source;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException or System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            Log.Instance.Trace($"Game Center: no picture for {game.Name}.", ex);
        }

        return null;
    }
}
