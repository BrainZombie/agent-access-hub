using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using AdminLauncher;

internal static class MakeIcon
{
    private static void Main(string[] args)
    {
        int[] sizes = { 16, 24, 32, 48, 64, 128, 256 };
        using (BinaryWriter writer = new BinaryWriter(File.Create(args[0])))
        using (MemoryStream images = new MemoryStream())
        {
            writer.Write((short)0);
            writer.Write((short)1);
            writer.Write((short)sizes.Length);
            foreach (int size in sizes)
            {
                using (Bitmap icon = Artwork.Shield(size, Color.FromArgb(23, 107, 96)))
                using (MemoryStream png = new MemoryStream())
                {
                    icon.Save(png, ImageFormat.Png);
                    writer.Write((byte)size);
                    writer.Write((byte)size);
                    writer.Write((short)0);
                    writer.Write((short)1);
                    writer.Write((short)32);
                    writer.Write((int)png.Length);
                    writer.Write(6 + sizes.Length * 16 + (int)images.Length);
                    png.WriteTo(images);
                }
            }
            images.WriteTo(writer.BaseStream);
        }
    }
}
