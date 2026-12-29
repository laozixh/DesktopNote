using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DesktopNote
{
    internal sealed class EmojiBitmap
    {
        internal BitmapSource Image;
        internal Rect Bounds;
    }

    /// <summary>
    /// Renders color emoji glyphs from the Windows Segoe UI Emoji COLR/CPAL tables.
    /// WPF's text engine only draws the monochrome outline outline of color fonts,
    /// so the colored layers are drawn as vector Geometry layers into a bitmap.
    /// </summary>
    internal static class ColorEmoji
    {
        private static bool loadTried;
        private static bool loaded;
        private static GlyphTypeface typeface;
        private static Dictionary<string, byte[]> tables;
        private static readonly Dictionary<string, EmojiBitmap> cache =
            new Dictionary<string, EmojiBitmap>();
        private static readonly Dictionary<int, bool> colorGlyphCache =
            new Dictionary<int, bool>();
        private const int MaxImageCacheEntries = 512;
        private const int MaxColorGlyphCacheEntries = 8192;
        private static readonly int[][] EmptyLayers = new int[0][];

        private static void EnsureLoaded()
        {
            if (loadTried) return;
            loadTried = true;
            try {
                string fontPath = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "seguiemj.ttf");
                if (!File.Exists(fontPath)) {
                    fontPath = Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                        "Fonts\\seguiemj.ttf");
                }
                if (!File.Exists(fontPath)) return;

                byte[] data = File.ReadAllBytes(fontPath);
                if (data.Length < 12) return;
                int numTables = ReadUInt16(data, 4);
                tables = new Dictionary<string, byte[]>(StringComparer.Ordinal);
                for (int i = 0; i < numTables; i++) {
                    int rec = 12 + i * 16;
                    if (rec + 16 > data.Length) break;
                    string tag = Encoding.ASCII.GetString(data, rec, 4);
                    int off = (int)ReadUInt32(data, rec + 8);
                    int len = (int)ReadUInt32(data, rec + 12);
                    if (off < 0 || len < 0 || off + len > data.Length) continue;
                    byte[] t = new byte[len];
                    Array.Copy(data, off, t, 0, len);
                    tables[tag] = t;
                }
                typeface = new GlyphTypeface(new Uri(fontPath));
                loaded = true;
            }
            catch {
                loaded = false;
            }
        }

        private static ushort ReadUInt16(byte[] b, int o)
        {
            return (ushort)((b[o] << 8) | b[o + 1]);
        }

        private static uint ReadUInt32(byte[] b, int o)
        {
            return (uint)((b[o] << 24) | (b[o + 1] << 16) | (b[o + 2] << 8) | b[o + 3]);
        }

        private static int[][] GetLayers(ushort glyphId)
        {
            if (tables == null) return EmptyLayers;
            byte[] colr;
            if (!tables.TryGetValue("COLR", out colr) || colr.Length < 14) return EmptyLayers;

            int numBase = ReadUInt16(colr, 2);
            int baseOff = (int)ReadUInt32(colr, 4);
            int layerOff = (int)ReadUInt32(colr, 8);
            int numLayer = ReadUInt16(colr, 12);
            if (baseOff < 0 || layerOff < 0) return EmptyLayers;

            for (int i = 0; i < numBase; i++) {
                int r = baseOff + i * 6;
                if (r + 6 > colr.Length) break;
                ushort g = ReadUInt16(colr, r);
                if (g != glyphId) continue;
                int first = ReadUInt16(colr, r + 2);
                int count = ReadUInt16(colr, r + 4);
                if (count <= 0) return EmptyLayers;
                var layers = new List<int[]>(count);
                for (int j = 0; j < count && first + j < numLayer; j++) {
                    int lr = layerOff + (first + j) * 4;
                    if (lr + 4 > colr.Length) break;
                    layers.Add(new int[] { ReadUInt16(colr, lr), ReadUInt16(colr, lr + 2) });
                }
                return layers.Count == 0 ? EmptyLayers : layers.ToArray();
            }
            return EmptyLayers;
        }

        private static Color PaletteColor(int index)
        {
            byte[] cpal;
            if (tables == null || !tables.TryGetValue("CPAL", out cpal) || cpal.Length < 12) {
                return Colors.Black;
            }
            int numPalettes = ReadUInt16(cpal, 4);
            int colorOff = (int)ReadUInt32(cpal, 8);
            int first = numPalettes > 0 && cpal.Length >= 14 ? ReadUInt16(cpal, 12) : 0;
            int rec = colorOff + (first + index) * 4;
            if (rec < 0 || rec + 4 > cpal.Length) return Colors.Black;
            byte b = cpal[rec];
            byte g = cpal[rec + 1];
            byte r = cpal[rec + 2];
            byte a = cpal[rec + 3];
            return Color.FromArgb(a, r, g, b);
        }

        private static bool TryGetGlyph(int codepoint, out ushort gid)
        {
            gid = 0;
            EnsureLoaded();
            if (!loaded || typeface == null || typeface.CharacterToGlyphMap == null) return false;
            return typeface.CharacterToGlyphMap.TryGetValue(codepoint, out gid);
        }

        internal static bool HasColorGlyph(int codepoint)
        {
            bool cached;
            if (colorGlyphCache.TryGetValue(codepoint, out cached)) return cached;
            ushort gid;
            bool result = TryGetGlyph(codepoint, out gid) && GetLayers(gid).Length > 0;
            if (colorGlyphCache.Count >= MaxColorGlyphCacheEntries) colorGlyphCache.Clear();
            colorGlyphCache[codepoint] = result;
            return result;
        }

        internal static EmojiBitmap GetImage(int codepoint, double fontSize)
        {
            if (fontSize <= 0) return null;
            int halfPoints = (int)Math.Round(fontSize * 2.0);
            if (halfPoints < 4) return null;
            string key = codepoint.ToString("X", CultureInfo.InvariantCulture) + ":" + halfPoints.ToString(CultureInfo.InvariantCulture);
            EmojiBitmap cached;
            if (cache.TryGetValue(key, out cached)) return cached;

            ushort gid;
            if (!TryGetGlyph(codepoint, out gid)) return null;
            int[][] layers = GetLayers(gid);
            if (layers.Length == 0) return null;

            try {
                double scale = 2.0;
                double em = fontSize * scale;
                var drawings = new List<GeometryDrawing>();
                Rect bounds = Rect.Empty;
                foreach (int[] layer in layers) {
                    ushort lg = (ushort)layer[0];
                    int paletteIndex = layer[1];
                    Color c = paletteIndex == 0xFFFF ? Colors.Black : PaletteColor(paletteIndex);
                    Geometry geo = typeface.GetGlyphOutline(lg, em, em);
                    if (geo == null) continue;
                    Rect gb = geo.Bounds;
                    if (gb.IsEmpty) continue;
                    bounds.Union(gb);
                    var brush = new SolidColorBrush(c);
                    brush.Freeze();
                    drawings.Add(new GeometryDrawing(brush, null, geo));
                }
                if (drawings.Count == 0 || bounds.IsEmpty) return null;

                int pad = 2;
                int pixelW = (int)Math.Ceiling(bounds.Width) + pad * 2;
                int pixelH = (int)Math.Ceiling(bounds.Height) + pad * 2;
                if (pixelW <= 0 || pixelH <= 0) return null;

                var visual = new DrawingVisual();
                using (DrawingContext dc = visual.RenderOpen()) {
                    double tx = pad - bounds.Left;
                    double ty = pad - bounds.Top;
                    foreach (GeometryDrawing gd in drawings) {
                        dc.PushTransform(new TranslateTransform(tx, ty));
                        dc.DrawDrawing(gd);
                        dc.Pop();
                    }
                }
                var bmp = new RenderTargetBitmap(pixelW, pixelH, 96.0, 96.0, PixelFormats.Pbgra32);
                bmp.Render(visual);
                bmp.Freeze();

                var result = new EmojiBitmap();
                result.Image = bmp;
                // bounds in DIPs relative to the character origin at the original font size
                result.Bounds = new Rect(bounds.Left / scale, bounds.Top / scale,
                    bounds.Width / scale, bounds.Height / scale);
                if (cache.Count >= MaxImageCacheEntries) cache.Clear();
                cache[key] = result;
                return result;
            }
            catch {
                return null;
            }
        }
    }
}
