namespace Trove
{
    /// <summary>클립보드에서 읽은 PNG. GlobalAlloc이 크기를 올림해 끝에 쓰레기가 붙으므로 IEND까지만 쓴다.</summary>
    public sealed class PngData
    {
        static readonly byte[] Signature = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
        const int HeaderEnd = 8 + 8 + 13 + 4;

        public byte[] Bytes { get; private set; }
        public int Width { get; private set; }
        public int Height { get; private set; }

        PngData() { }

        /// <summary>온전한 PNG가 아니면 null.</summary>
        public static PngData Parse(byte[] raw)
        {
            if (raw.Length < HeaderEnd) return null;
            for (int i = 0; i < Signature.Length; i++) if (raw[i] != Signature[i]) return null;

            long at = Signature.Length;
            while (at + 12 <= raw.Length)
            {
                long next = at + 12 + (uint)BigEndian(raw, (int)at);
                if (next > raw.Length) return null;
                bool isEnd = raw[at + 4] == 'I' && raw[at + 5] == 'E' && raw[at + 6] == 'N' && raw[at + 7] == 'D';
                at = next;
                if (!isEnd) continue;

                byte[] bytes = raw;
                if (at < raw.Length)
                {
                    bytes = new byte[at];
                    System.Buffer.BlockCopy(raw, 0, bytes, 0, bytes.Length);
                }
                return new PngData { Bytes = bytes, Width = BigEndian(raw, 16), Height = BigEndian(raw, 20) };
            }
            return null;
        }

        static int BigEndian(byte[] data, int at)
        {
            return data[at] << 24 | data[at + 1] << 16 | data[at + 2] << 8 | data[at + 3];
        }
    }
}
