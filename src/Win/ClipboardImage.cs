using System;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Trove
{
    public static class ClipboardImage
    {
        const int InfoHeaderSize = 40;

        /// <summary>CF_DIB에는 BMP 파일 헤더가 없다. 붙여서 읽는다.</summary>
        public static byte[] DibToPng(byte[] dib)
        {
            return ImageThread.Run(() => EncodePng(dib));
        }

        static byte[] EncodePng(byte[] dib)
        {
            const int FileHeaderSize = 14, BitFields = 3, AlphaBitFields = 6;
            int headerSize = BitConverter.ToInt32(dib, 0);
            int bitCount = BitConverter.ToUInt16(dib, 14);
            int compression = BitConverter.ToInt32(dib, 16);
            int colors = BitConverter.ToInt32(dib, 32);
            if (colors == 0 && bitCount <= 8) colors = 1 << bitCount;
            int masks = headerSize != InfoHeaderSize ? 0 : compression == BitFields ? 12 : compression == AlphaBitFields ? 16 : 0;

            var bmp = new byte[FileHeaderSize + dib.Length];
            bmp[0] = (byte)'B';
            bmp[1] = (byte)'M';
            BitConverter.GetBytes(bmp.Length).CopyTo(bmp, 2);
            BitConverter.GetBytes(FileHeaderSize + headerSize + masks + colors * 4).CopyTo(bmp, 10);
            Buffer.BlockCopy(dib, 0, bmp, FileHeaderSize, dib.Length);

            var frame = BitmapFrame.Create(new MemoryStream(bmp), BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(frame, null, null, null));
            var png = new MemoryStream();
            encoder.Save(png);
            return png.ToArray();
        }

        /// <summary>CF_DIB는 투명도를 전하지 못하므로 흰 바탕에 합친다.</summary>
        public static byte[] PngToDib(byte[] png)
        {
            return ImageThread.Run(() => DecodeToDib(png));
        }

        static byte[] DecodeToDib(byte[] png)
        {
            var frame = BitmapFrame.Create(new MemoryStream(png), BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad);
            var source = new FormatConvertedBitmap(frame, PixelFormats.Pbgra32, null, 0);
            int width = source.PixelWidth, height = source.PixelHeight, stride = width * 4;
            var topDown = new byte[stride * height];
            source.CopyPixels(topDown, stride, 0);

            var dib = new byte[InfoHeaderSize + topDown.Length];
            BitConverter.GetBytes(InfoHeaderSize).CopyTo(dib, 0);
            BitConverter.GetBytes(width).CopyTo(dib, 4);
            BitConverter.GetBytes(height).CopyTo(dib, 8);
            dib[12] = 1;
            dib[14] = 32;
            BitConverter.GetBytes(topDown.Length).CopyTo(dib, 20);
            for (int y = 0; y < height; y++)
            {
                int from = y * stride, to = InfoHeaderSize + (height - 1 - y) * stride;
                for (int x = 0; x < stride; x += 4)
                {
                    int white = 255 - topDown[from + x + 3];
                    dib[to + x] = (byte)(topDown[from + x] + white);
                    dib[to + x + 1] = (byte)(topDown[from + x + 1] + white);
                    dib[to + x + 2] = (byte)(topDown[from + x + 2] + white);
                    dib[to + x + 3] = 255;
                }
            }
            return dib;
        }

        public static ImageSource Thumbnail(byte[] png, int maxWidth, int maxHeight)
        {
            return ImageThread.Run(() => DecodeSmall(png, maxWidth, maxHeight));
        }

        static ImageSource DecodeSmall(byte[] png, int maxWidth, int maxHeight)
        {
            var size = PngData.Parse(png);
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            if ((long)size.Width * maxHeight > (long)size.Height * maxWidth) image.DecodePixelWidth = Math.Min(size.Width, maxWidth);
            else image.DecodePixelHeight = Math.Min(size.Height, maxHeight);
            image.StreamSource = new MemoryStream(png);
            image.EndInit();
            image.Freeze();
            return image;
        }
    }
}
