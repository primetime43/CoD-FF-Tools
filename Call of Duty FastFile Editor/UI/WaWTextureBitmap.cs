using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using FastFileLib;

namespace Call_of_Duty_FastFile_Editor.UI;

internal static class WaWTextureBitmap
{
    public static Bitmap Create(WaWModelTexture texture)
    {
        var bitmap = new Bitmap(texture.Width, texture.Height, PixelFormat.Format32bppArgb);
        var data = bitmap.LockBits(new Rectangle(0, 0, texture.Width, texture.Height), ImageLockMode.WriteOnly, bitmap.PixelFormat);
        try
        {
            int[] pixels = texture.Pixels.ToArray();
            for (int row = 0; row < texture.Height; row++)
                Marshal.Copy(pixels, row * texture.Width, data.Scan0 + row * data.Stride, texture.Width);
        }
        finally
        {
            bitmap.UnlockBits(data);
        }
        return bitmap;
    }
}
