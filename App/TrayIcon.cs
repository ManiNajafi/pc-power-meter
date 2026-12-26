using System;
using System.Drawing;
using System.Drawing.Text;

namespace PowerMeterApp
{
    public static class TrayIcon
    {
        /// <summary>Draws the text as large as fits in a square tray icon.</summary>
        public static Bitmap Render(string text, int size, Color color)
        {
            var bmp = new Bitmap(size, size);
            using (var g = Graphics.FromImage(bmp))
            using (var brush = new SolidBrush(color))
            using (var fmt = new StringFormat(StringFormat.GenericTypographic))
            {
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                for (float px = size; px >= 5; px -= 0.5f)
                    using (var font = new Font("Segoe UI", px, FontStyle.Bold, GraphicsUnit.Pixel))
                    {
                        var s = g.MeasureString(text, font, PointF.Empty, fmt);
                        if (s.Width > size) continue;
                        g.DrawString(text, font, brush, (size - s.Width) / 2, (size - s.Height) / 2, fmt);
                        break;
                    }
            }
            return bmp;
        }
    }
}