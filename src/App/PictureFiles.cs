using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Trove
{
    /// <summary>디스크에 있는 이미지 파일의 미리보기. WebP와 HEIC은 Windows에 코덱이 있어야 열린다.</summary>
    public static class PictureFiles
    {
        const int PreviewSize = 800, FullSize = 8000;
        const long MaxBytes = 256L << 20;
        // 클라우드에만 있는 파일. 읽으면 내려받기 시작한다.
        const FileAttributes OnlineOnly = FileAttributes.Offline | (FileAttributes)0x00400000 | (FileAttributes)0x00040000;

        static readonly HashSet<string> Extensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".png", ".jpg", ".jpeg", ".jpe", ".jfif", ".bmp", ".dib", ".gif", ".tif", ".tiff", ".ico", ".webp", ".heic", ".heif", ".avif",
        };

        /// <summary>이미지 파일이면 미리보기를 단다. 디스크는 고른 뒤에 읽는다.</summary>
        public static void AddPreview(Row row, string path, string info)
        {
            string extension = Path.GetExtension(path);
            if (!Extensions.Contains(extension)) return;
            string kind = extension.Substring(1).ToUpperInvariant();
            row.LoadPreview = () => new Preview { Info = string.IsNullOrEmpty(info) ? kind : kind + " · " + info };
            row.LoadLargePicture = () => Load(path, PreviewSize, false);
            row.LoadFullPicture = () => Load(path, FullSize, true);
        }

        /// <summary>열 수 없는 파일이면 null.</summary>
        /// <param name="download">클라우드에만 있는 파일도 내려받아 연다.</param>
        public static ImageSource Load(string path, int maxSide, bool download)
        {
            try
            {
                if (!download && (File.GetAttributes(path) & OnlineOnly) != 0) return null;
                var bytes = Read(path);
                return bytes == null ? null : ImageThread.Run(() => Decode(bytes, maxSide));
            }
            catch (Exception e)
            {
                // 깨진 파일과 없는 코덱은 WIC가 여러 형식의 예외로 알린다.
                if (e is IOException || e is UnauthorizedAccessException || e is NotSupportedException || e is FormatException || e is ArgumentException
                    || e is InvalidOperationException || e is OverflowException || e is OutOfMemoryException || e is ExternalException) return null;
                throw;
            }
        }

        static byte[] Read(string path)
        {
            using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                if (file.Length == 0 || file.Length > MaxBytes) return null;
                var bytes = new byte[file.Length];
                int at = 0, read;
                while (at < bytes.Length && (read = file.Read(bytes, at, bytes.Length - at)) > 0) at += read;
                return bytes;
            }
        }

        static ImageSource Decode(byte[] bytes, int maxSide)
        {
            var decoder = BitmapDecoder.Create(new MemoryStream(bytes), BitmapCreateOptions.IgnoreColorProfile | BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
            if (decoder is IconBitmapDecoder)
            {
                var largest = decoder.Frames.OrderByDescending(f => f.PixelWidth).ThenByDescending(f => f.Format.BitsPerPixel).First();
                return AtScreenDpi(largest);
            }

            var frame = decoder.Frames[0];
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            // 긴 변을 줄이면 돌린 뒤에도 maxSide를 넘지 않는다.
            if (frame.PixelWidth >= frame.PixelHeight) image.DecodePixelWidth = Math.Min(frame.PixelWidth, maxSide);
            else image.DecodePixelHeight = Math.Min(frame.PixelHeight, maxSide);
            image.Rotation = RotationOf(frame);
            image.StreamSource = new MemoryStream(bytes);
            image.EndInit();
            return AtScreenDpi(image);
        }

        // 휴대폰 사진은 눕혀 저장하고 돌릴 방향만 적어 둔다. WPF는 이 값을 무시한다.
        static Rotation RotationOf(BitmapFrame frame)
        {
            object orientation = null;
            try
            {
                var metadata = frame.Metadata as BitmapMetadata;
                if (metadata != null) orientation = metadata.GetQuery("System.Photo.Orientation");
            }
            catch (NotSupportedException) { }
            catch (InvalidOperationException) { }
            catch (IOException) { }
            catch (ArgumentException) { }
            if (!(orientation is ushort)) return Rotation.Rotate0;
            switch ((ushort)orientation)
            {
                case 3: return Rotation.Rotate180;
                case 6: return Rotation.Rotate90;
                case 8: return Rotation.Rotate270;
                default: return Rotation.Rotate0;
            }
        }

        // 인쇄용 DPI가 적힌 사진은 WPF가 그만큼 작게 그린다.
        static BitmapSource AtScreenDpi(BitmapSource source)
        {
            const double ScreenDpi = 96;
            if (!(source is BitmapFrame) && Math.Abs(source.DpiX - ScreenDpi) < 1 && Math.Abs(source.DpiY - ScreenDpi) < 1)
            {
                source.Freeze();
                return source;
            }
            int stride = (source.PixelWidth * source.Format.BitsPerPixel + 7) / 8;
            var pixels = new byte[stride * source.PixelHeight];
            source.CopyPixels(pixels, stride, 0);
            var copy = BitmapSource.Create(source.PixelWidth, source.PixelHeight, ScreenDpi, ScreenDpi, source.Format, source.Palette, pixels, stride);
            copy.Freeze();
            return copy;
        }
    }
}
