using System;
using System.Buffers;
using System.Security.Cryptography;
using ZstdSharp;

namespace FeverLauncherClient.Services
{
    /// <summary>
    /// Decodes the payloads of the NetEase distribution API: AES-CTR (zero nonce,
    /// zero initial value) followed by an optional zstd frame.
    /// </summary>
    public static class NeteasePayloadCodec
    {
        public static byte[] Decode(byte[] ciphertext, string hexKey, int compressMethod)
        {
            if (ciphertext == null)
            {
                throw new ArgumentNullException(nameof(ciphertext));
            }

            byte[] key = HexToBytes(hexKey);
            if (key.Length != 16 && key.Length != 24 && key.Length != 32)
            {
                throw new ArgumentException("AES 密钥长度无效。", nameof(hexKey));
            }

            byte[] plain = AesCtrDecrypt(ciphertext, key);

            switch (compressMethod)
            {
                case 0:
                    return plain;
                case 2:
                    return ZstdDecompress(plain);
                default:
                    throw new NotSupportedException("未知的压缩方式: " + compressMethod);
            }
        }

        /// <summary>AES-CTR with a zero 16-byte nonce/counter block (PyCryptodome defaults).</summary>
        public static byte[] AesCtrDecrypt(byte[] ciphertext, byte[] key)
        {
            byte[] output = new byte[ciphertext.Length];
            if (ciphertext.Length == 0)
            {
                return output;
            }

            using (Aes aes = Aes.Create())
            {
                aes.Key = key;
                aes.Mode = CipherMode.ECB;
                aes.Padding = PaddingMode.None;

                using (ICryptoTransform encryptor = aes.CreateEncryptor())
                {
                    const int BlocksPerBatch = 2048;
                    byte[] counters = new byte[BlocksPerBatch * 16];
                    byte[] keystream = new byte[BlocksPerBatch * 16];

                    int offset = 0;
                    ulong counter = 0;

                    while (offset < ciphertext.Length)
                    {
                        int remaining = ciphertext.Length - offset;
                        int blocks = Math.Min(BlocksPerBatch, (remaining + 15) / 16);

                        for (int block = 0; block < blocks; block++)
                        {
                            WriteCounter(counters, block * 16, counter);
                            counter++;
                        }

                        int counterBytes = blocks * 16;
                        encryptor.TransformBlock(counters, 0, counterBytes, keystream, 0);

                        int bytes = Math.Min(counterBytes, remaining);
                        for (int i = 0; i < bytes; i++)
                        {
                            output[offset + i] = (byte)(ciphertext[offset + i] ^ keystream[i]);
                        }

                        offset += bytes;
                    }
                }
            }

            return output;
        }

        private static void WriteCounter(byte[] buffer, int offset, ulong value)
        {
            // 16-byte big-endian counter whose upper 64 bits stay zero.
            for (int i = 0; i < 8; i++)
            {
                buffer[offset + i] = 0;
            }

            for (int i = 7; i >= 0; i--)
            {
                buffer[offset + 8 + i] = (byte)(value & 0xFF);
                value >>= 8;
            }
        }

        public static byte[] ZstdDecompress(byte[] data)
        {
            using (var decompressor = new Decompressor())
            {
                // ZstdSharp's array overload rejects an exactly sized destination,
                // so always go through the streaming API with a pre-sized buffer.
                ulong size = Decompressor.GetDecompressedSize(data, 0, data.Length);
                int capacity = size > 0 && size < int.MaxValue
                    ? (int)size
                    : Math.Max(1 << 16, data.Length * 4);

                return ZstdDecompressStream(decompressor, data, capacity);
            }
        }

        private static byte[] ZstdDecompressStream(Decompressor decompressor, byte[] data, int capacity)
        {
            var input = new ReadOnlySpan<byte>(data);
            byte[] output = new byte[Math.Max(capacity, 1 << 16)];
            int consumed = 0;
            int produced = 0;

            while (true)
            {
                int consumedNow;
                int producedNow;
                OperationStatus status = decompressor.UnwrapStream(
                    input.Slice(consumed),
                    new Span<byte>(output, produced, output.Length - produced),
                    out consumedNow,
                    out producedNow);

                consumed += consumedNow;
                produced += producedNow;

                if (status == OperationStatus.Done)
                {
                    break;
                }

                if (status == OperationStatus.DestinationTooSmall)
                {
                    Array.Resize(ref output, output.Length * 2);
                    continue;
                }

                throw new InvalidOperationException("zstd 解压失败: " + status);
            }

            if (produced != output.Length)
            {
                Array.Resize(ref output, produced);
            }

            return output;
        }
        public static byte[] HexToBytes(string hex)
        {
            if (string.IsNullOrWhiteSpace(hex))
            {
                throw new ArgumentException("AES 密钥为空。", nameof(hex));
            }

            string value = hex.Trim();
            if (value.Length % 2 != 0)
            {
                throw new ArgumentException("AES 密钥不是合法的十六进制字符串。", nameof(hex));
            }

            var bytes = new byte[value.Length / 2];
            for (int i = 0; i < bytes.Length; i++)
            {
                bytes[i] = Convert.ToByte(value.Substring(i * 2, 2), 16);
            }

            return bytes;
        }
    }
}
