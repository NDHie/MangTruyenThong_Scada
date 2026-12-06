using System.Collections.Generic;

namespace MangTruyenThong.Services
{
    /// <summary>
    /// Tách khung ảnh JPEG hoàn chỉnh từ luồng byte TCP bằng cách duyệt marker độ dài biến đổi
    /// qua Start-Of-Scan (0xFF 0xDA), tránh cắt nhầm vào 0xFF 0xD9 bên trong EXIF thumbnail.
    /// </summary>
    public static class JpegFrameExtractor
    {
        public static bool TryFindCompleteJpegFrame(IReadOnlyList<byte> buffer, out int soi, out int eoi)
        {
            soi = -1;
            eoi = -1;
            if (buffer == null || buffer.Count < 4)
                return false;

            for (int i = 0; i < buffer.Count - 1; i++)
            {
                if (buffer[i] == 0xFF && buffer[i + 1] == 0xD8)
                {
                    soi = i;
                    break;
                }
            }

            if (soi < 0)
                return false;

            int pos = soi + 2;
            while (pos < buffer.Count - 1)
            {
                if (buffer[pos] != 0xFF)
                {
                    pos++;
                    continue;
                }

                while (pos + 1 < buffer.Count && buffer[pos + 1] == 0xFF)
                    pos++;

                if (pos + 1 >= buffer.Count)
                    return false;

                byte marker = buffer[pos + 1];

                if (marker == 0x00 || marker == 0x01 || marker == 0xD8 || (marker >= 0xD0 && marker <= 0xD7))
                {
                    pos += 2;
                    continue;
                }

                if (marker == 0xD9)
                {
                    eoi = pos + 1;
                    return true;
                }

                if (pos + 3 >= buffer.Count)
                    return false;

                int segLen = (buffer[pos + 2] << 8) | buffer[pos + 3];
                if (segLen < 2)
                {
                    pos += 2;
                    continue;
                }

                int nextPos = pos + 2 + segLen;
                if (nextPos > buffer.Count)
                    return false;

                if (marker == 0xDA)
                {
                    int scanPos = nextPos;
                    while (scanPos < buffer.Count - 1)
                    {
                        if (buffer[scanPos] != 0xFF)
                        {
                            scanPos++;
                            continue;
                        }

                        byte next = buffer[scanPos + 1];
                        if (next == 0x00 || (next >= 0xD0 && next <= 0xD7))
                        {
                            scanPos += 2;
                            continue;
                        }

                        if (next == 0xFF)
                        {
                            scanPos++;
                            continue;
                        }

                        if (next == 0xD9)
                        {
                            eoi = scanPos + 1;
                            return true;
                        }

                        break;
                    }

                    if (scanPos >= buffer.Count - 1)
                        return false;

                    pos = scanPos;
                    continue;
                }

                pos = nextPos;
            }

            return false;
        }
    }
}
