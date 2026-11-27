using System;
using System.Collections.Generic;
using System.Text;

namespace FeverLauncherClient.Services
{
    /// <summary>One slice of a physical chunk that belongs at a file offset.</summary>
    public sealed class ChunkBlock
    {
        public long TargetOffset { get; set; }

        public long Size { get; set; }

        public long ChunkOffset { get; set; }

        public string ChunkId { get; set; }

        public string Md5 { get; set; }
    }

    /// <summary>Decoded index of one file: slice map + physical chunk URLs.</summary>
    public sealed class FileChunkIndex
    {
        public FileChunkIndex()
        {
            Blocks = new List<ChunkBlock>();
            ChunkUrls = new Dictionary<string, string>(StringComparer.Ordinal);
        }

        public List<ChunkBlock> Blocks { get; private set; }

        public Dictionary<string, string> ChunkUrls { get; private set; }
    }

    /// <summary>
    /// Minimal protobuf reader for the NetEase file index:
    /// field 8 = block (target_offset, size, chunk_offset, md5, chunk_id),
    /// field 9 = chunk download entry (chunk_id, url).
    /// </summary>
    public static class DownloadIndexParser
    {
        private const int FieldBlock = 8;
        private const int FieldChunk = 9;

        public static FileChunkIndex Parse(byte[] data)
        {
            if (data == null)
            {
                throw new ArgumentNullException(nameof(data));
            }

            var index = new FileChunkIndex();
            int position = 0;
            while (position < data.Length)
            {
                ulong tagWire = ReadVarint(data, ref position);
                int wireType = (int)(tagWire & 7);
                int tag = (int)(tagWire >> 3);

                if (wireType != 2)
                {
                    SkipField(data, ref position, wireType);
                    continue;
                }

                byte[] payload = ReadLengthDelimited(data, ref position);

                if (tag == FieldBlock)
                {
                    ChunkBlock block = ParseBlock(payload);
                    if (block != null)
                    {
                        index.Blocks.Add(block);
                    }
                }
                else if (tag == FieldChunk)
                {
                    string chunkId;
                    string url;
                    ParseChunkEntry(payload, out chunkId, out url);
                    if (!string.IsNullOrEmpty(chunkId))
                    {
                        index.ChunkUrls[chunkId] = url;
                    }
                }
            }

            return index;
        }

        private static ChunkBlock ParseBlock(byte[] payload)
        {
            var block = new ChunkBlock();
            int position = 0;
            while (position < payload.Length)
            {
                ulong tagWire = ReadVarint(payload, ref position);
                int wireType = (int)(tagWire & 7);
                int tag = (int)(tagWire >> 3);

                if (wireType == 0)
                {
                    ulong value = ReadVarint(payload, ref position);
                    switch (tag)
                    {
                        case 1:
                            block.TargetOffset = (long)value;
                            break;
                        case 2:
                            block.Size = (long)value;
                            break;
                        case 7:
                            block.ChunkOffset = (long)value;
                            break;
                    }
                }
                else if (wireType == 2)
                {
                    byte[] value = ReadLengthDelimited(payload, ref position);
                    string text = Encoding.UTF8.GetString(value);
                    if (tag == 4)
                    {
                        block.Md5 = text;
                    }
                    else if (tag == 6)
                    {
                        block.ChunkId = text;
                    }
                }
                else
                {
                    SkipField(payload, ref position, wireType);
                }
            }

            return block;
        }

        private static void ParseChunkEntry(byte[] payload, out string chunkId, out string url)
        {
            chunkId = null;
            url = null;
            int position = 0;
            while (position < payload.Length)
            {
                ulong tagWire = ReadVarint(payload, ref position);
                int wireType = (int)(tagWire & 7);
                int tag = (int)(tagWire >> 3);

                if (wireType == 2)
                {
                    byte[] value = ReadLengthDelimited(payload, ref position);
                    if (tag == 1)
                    {
                        chunkId = Encoding.UTF8.GetString(value);
                    }
                    else if (tag == 4)
                    {
                        url = Encoding.UTF8.GetString(value);
                    }
                }
                else
                {
                    SkipField(payload, ref position, wireType);
                }
            }
        }

        private static ulong ReadVarint(byte[] data, ref int position)
        {
            ulong result = 0;
            int shift = 0;
            while (true)
            {
                byte current = data[position];
                position++;
                result |= (ulong)(current & 0x7F) << shift;
                shift += 7;
                if ((current & 0x80) == 0)
                {
                    break;
                }

                if (position >= data.Length)
                {
                    throw new FormatException("索引数据中的 varint 不完整。");
                }
            }

            return result;
        }

        private static byte[] ReadLengthDelimited(byte[] data, ref int position)
        {
            ulong length = ReadVarint(data, ref position);
            if (length > int.MaxValue || position + (long)length > data.Length)
            {
                throw new FormatException("索引数据中的长度字段无效。");
            }

            var value = new byte[(int)length];
            Buffer.BlockCopy(data, position, value, 0, (int)length);
            position += (int)length;
            return value;
        }

        private static void SkipField(byte[] data, ref int position, int wireType)
        {
            switch (wireType)
            {
                case 0:
                    ReadVarint(data, ref position);
                    break;
                case 1:
                    position += 8;
                    break;
                case 2:
                    ulong length = ReadVarint(data, ref position);
                    position += (int)length;
                    break;
                case 5:
                    position += 4;
                    break;
                default:
                    throw new FormatException("不支持的 protobuf wire type: " + wireType);
            }
        }
    }
}
