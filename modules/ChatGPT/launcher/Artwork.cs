using System.Drawing;
using System.Drawing.Drawing2D;

namespace AdminLauncher
{
    internal static class Artwork
    {
        public static Bitmap Shield(int size, Color color)
        {
            Bitmap bitmap = new Bitmap(size, size);
            using (Graphics g = Graphics.FromImage(bitmap))
            using (GraphicsPath shield = new GraphicsPath())
            using (SolidBrush fill = new SolidBrush(color))
            using (Pen stroke = new Pen(Color.White, 5.2f))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.ScaleTransform(size / 64f, size / 64f);
                shield.AddLines(new[] { new Point(32, 2), new Point(58, 11), new Point(58, 26) });
                shield.AddBezier(58, 26, 58, 45, 45, 56, 32, 62);
                shield.AddBezier(32, 62, 19, 56, 6, 45, 6, 26);
                shield.AddLine(6, 26, 6, 11);
                shield.CloseFigure();
                g.FillPath(fill, shield);
                stroke.StartCap = stroke.EndCap = LineCap.Round;
                stroke.LineJoin = LineJoin.Round;
                g.DrawLines(stroke, new[] { new Point(21, 31), new Point(32, 20), new Point(43, 31) });
                g.DrawLine(stroke, 32, 22, 32, 44);
            }
            return bitmap;
        }
    }
}
