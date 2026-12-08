using System;
using System.Collections.Generic;
using System.Text;

namespace AIQuotaHUD
{
    /// <summary>
    /// Minimal ISO-18004 QR Code encoder (Byte mode, ECC Level L, Versions 1-6).
    /// Supports UTF-8 payloads up to 134 bytes with zero external dependencies.
    /// </summary>
    public static class QrCode
    {
        private struct VersionSpec
        {
            public int Version;
            public int Size;
            public int MaxBytes;
            public int Blocks;
            public int DataPerBlock;
            public int EccPerBlock;
            public int[] AlignCenters;
        }

        private static readonly VersionSpec[] Specs = new VersionSpec[]
        {
            new VersionSpec { Version = 1, Size = 21, MaxBytes = 17,  Blocks = 1, DataPerBlock = 19,  EccPerBlock = 7,  AlignCenters = new int[0] },
            new VersionSpec { Version = 2, Size = 25, MaxBytes = 32,  Blocks = 1, DataPerBlock = 34,  EccPerBlock = 10, AlignCenters = new int[] { 6, 18 } },
            new VersionSpec { Version = 3, Size = 29, MaxBytes = 53,  Blocks = 1, DataPerBlock = 55,  EccPerBlock = 15, AlignCenters = new int[] { 6, 22 } },
            new VersionSpec { Version = 4, Size = 33, MaxBytes = 78,  Blocks = 1, DataPerBlock = 80,  EccPerBlock = 20, AlignCenters = new int[] { 6, 26 } },
            new VersionSpec { Version = 5, Size = 37, MaxBytes = 106, Blocks = 1, DataPerBlock = 108, EccPerBlock = 26, AlignCenters = new int[] { 6, 30 } },
            new VersionSpec { Version = 6, Size = 41, MaxBytes = 134, Blocks = 2, DataPerBlock = 68,  EccPerBlock = 18, AlignCenters = new int[] { 6, 34 } }
        };

        private static readonly int[] GfExp = BuildGfExp();
        private static readonly int[] GfLog = BuildGfLog(GfExp);

        private static int[] BuildGfExp()
        {
            int[] exp = new int[512];
            int x = 1;
            for (int i = 0; i < 255; i++)
            {
                exp[i] = x;
                x <<= 1;
                if ((x & 0x100) != 0)
                {
                    x ^= 0x11D;
                }
            }
            for (int i = 255; i < 512; i++)
            {
                exp[i] = exp[i - 255];
            }
            return exp;
        }

        private static int[] BuildGfLog(int[] exp)
        {
            int[] log = new int[256];
            for (int i = 0; i < 255; i++)
            {
                log[exp[i]] = i;
            }
            return log;
        }

        private static int GfMul(int a, int b)
        {
            if (a == 0 || b == 0) return 0;
            return GfExp[GfLog[a] + GfLog[b]];
        }

        private static byte[] ComputeReedSolomon(byte[] data, int eccLen)
        {
            int[] gen = new int[eccLen + 1];
            gen[0] = 1;
            for (int i = 0; i < eccLen; i++)
            {
                int root = GfExp[i];
                for (int j = i + 1; j >= 1; j--)
                {
                    gen[j] = gen[j - 1] ^ GfMul(gen[j], root);
                }
                gen[0] = GfMul(gen[0], root);
            }

            // Use generator ordered from highest degree (1) down to constant term
            int[] rem = new int[eccLen];
            for (int i = 0; i < data.Length; i++)
            {
                int factor = data[i] ^ rem[0];
                for (int j = 0; j < eccLen - 1; j++)
                {
                    rem[j] = rem[j + 1];
                }
                rem[eccLen - 1] = 0;
                if (factor != 0)
                {
                    for (int j = 0; j < eccLen; j++)
                    {
                        rem[j] ^= GfMul(gen[eccLen - 1 - j], factor);
                    }
                }
            }

            byte[] ecc = new byte[eccLen];
            for (int i = 0; i < eccLen; i++)
            {
                ecc[i] = (byte)rem[i];
            }
            return ecc;
        }

        public static bool[,] Encode(string text)
        {
            byte[] payload = Encoding.UTF8.GetBytes(text ?? string.Empty);
            VersionSpec spec = Specs[Specs.Length - 1];
            bool found = false;
            for (int i = 0; i < Specs.Length; i++)
            {
                if (payload.Length <= Specs[i].MaxBytes)
                {
                    spec = Specs[i];
                    found = true;
                    break;
                }
            }
            if (!found)
            {
                byte[] trimmed = new byte[spec.MaxBytes];
                Array.Copy(payload, 0, trimmed, 0, spec.MaxBytes);
                payload = trimmed;
            }

            int totalDataBytes = spec.Blocks * spec.DataPerBlock;
            List<int> bits = new List<int>(totalDataBytes * 8);

            // Byte mode (0100) + 8-bit length
            AppendBits(bits, 0x4, 4);
            AppendBits(bits, payload.Length, 8);
            for (int i = 0; i < payload.Length; i++)
            {
                AppendBits(bits, payload[i], 8);
            }

            int maxBits = totalDataBytes * 8;
            int terminator = Math.Min(4, maxBits - bits.Count);
            AppendBits(bits, 0, terminator);
            while (bits.Count % 8 != 0)
            {
                bits.Add(0);
            }

            byte[] dataBytes = new byte[totalDataBytes];
            int idx = 0;
            for (int b = 0; b < bits.Count; b += 8)
            {
                int val = 0;
                for (int k = 0; k < 8; k++)
                {
                    val = (val << 1) | bits[b + k];
                }
                dataBytes[idx++] = (byte)val;
            }

            int padToggle = 0;
            while (idx < totalDataBytes)
            {
                dataBytes[idx++] = (byte)(padToggle == 0 ? 0xEC : 0x11);
                padToggle ^= 1;
            }

            // Build blocks & ECC
            List<byte[]> dataBlocks = new List<byte[]>();
            List<byte[]> eccBlocks = new List<byte[]>();
            for (int blk = 0; blk < spec.Blocks; blk++)
            {
                byte[] chunk = new byte[spec.DataPerBlock];
                Array.Copy(dataBytes, blk * spec.DataPerBlock, chunk, 0, spec.DataPerBlock);
                dataBlocks.Add(chunk);
                eccBlocks.Add(ComputeReedSolomon(chunk, spec.EccPerBlock));
            }

            List<int> streamBits = new List<int>((totalDataBytes + spec.Blocks * spec.EccPerBlock) * 8 + 8);
            for (int i = 0; i < spec.DataPerBlock; i++)
            {
                for (int blk = 0; blk < spec.Blocks; blk++)
                {
                    AppendBits(streamBits, dataBlocks[blk][i], 8);
                }
            }
            for (int i = 0; i < spec.EccPerBlock; i++)
            {
                for (int blk = 0; blk < spec.Blocks; blk++)
                {
                    AppendBits(streamBits, eccBlocks[blk][i], 8);
                }
            }

            int size = spec.Size;
            bool[,] isFunction = new bool[size, size];
            bool[,] baseMatrix = BuildBaseFunctionMatrix(spec, isFunction);

            // Pick lowest-penalty mask among 0..7
            bool[,] bestMatrix = null;
            int bestPenalty = int.MaxValue;

            for (int mask = 0; mask < 8; mask++)
            {
                bool[,] cand = (bool[,])baseMatrix.Clone();
                PlaceDataBits(cand, isFunction, streamBits, mask);
                WriteFormatInfo(cand, mask);
                int penalty = ComputePenalty(cand);
                if (penalty < bestPenalty)
                {
                    bestPenalty = penalty;
                    bestMatrix = cand;
                }
            }

            return bestMatrix;
        }

        private static void AppendBits(List<int> bits, int val, int count)
        {
            for (int i = count - 1; i >= 0; i--)
            {
                bits.Add((val >> i) & 1);
            }
        }

        private static bool[,] BuildBaseFunctionMatrix(VersionSpec spec, bool[,] isFunction)
        {
            int size = spec.Size;
            bool[,] m = new bool[size, size];

            DrawFinderPattern(m, isFunction, 0, 0, size);
            DrawFinderPattern(m, isFunction, 0, size - 7, size);
            DrawFinderPattern(m, isFunction, size - 7, 0, size);

            // Alignment patterns
            int[] c = spec.AlignCenters;
            for (int i = 0; i < c.Length; i++)
            {
                for (int j = 0; j < c.Length; j++)
                {
                    int r = c[i];
                    int col = c[j];
                    if (isFunction[r, col]) continue;
                    DrawAlignmentPattern(m, isFunction, r, col);
                }
            }

            // Timing patterns
            for (int i = 8; i < size - 8; i++)
            {
                bool dark = (i % 2) == 0;
                if (!isFunction[6, i])
                {
                    m[6, i] = dark;
                    isFunction[6, i] = true;
                }
                if (!isFunction[i, 6])
                {
                    m[i, 6] = dark;
                    isFunction[i, 6] = true;
                }
            }

            // Dark module & reserved format info cells
            m[size - 8, 8] = true;
            isFunction[size - 8, 8] = true;

            for (int i = 0; i < 9; i++)
            {
                if (i != 6)
                {
                    isFunction[8, i] = true;
                    isFunction[i, 8] = true;
                }
            }
            for (int i = 0; i < 8; i++)
            {
                isFunction[8, size - 1 - i] = true;
                if (i < 7)
                {
                    isFunction[size - 1 - i, 8] = true;
                }
            }

            return m;
        }

        private static void DrawFinderPattern(bool[,] m, bool[,] isFunction, int top, int left, int size)
        {
            for (int dy = -1; dy <= 7; dy++)
            {
                for (int dx = -1; dx <= 7; dx++)
                {
                    int r = top + dy;
                    int c = left + dx;
                    if (r < 0 || r >= size || c < 0 || c >= size) continue;

                    bool dark = (dx >= 0 && dx <= 6 && dy >= 0 && dy <= 6) &&
                                (dx == 0 || dx == 6 || dy == 0 || dy == 6 || (dx >= 2 && dx <= 4 && dy >= 2 && dy <= 4));
                    m[r, c] = dark;
                    isFunction[r, c] = true;
                }
            }
        }

        private static void DrawAlignmentPattern(bool[,] m, bool[,] isFunction, int cr, int cc)
        {
            for (int dy = -2; dy <= 2; dy++)
            {
                for (int dx = -2; dx <= 2; dx++)
                {
                    bool dark = Math.Abs(dx) == 2 || Math.Abs(dy) == 2 || (dx == 0 && dy == 0);
                    m[cr + dy, cc + dx] = dark;
                    isFunction[cr + dy, cc + dx] = true;
                }
            }
        }

        private static void PlaceDataBits(bool[,] m, bool[,] isFunction, List<int> bits, int mask)
        {
            int size = m.GetLength(0);
            int bitIdx = 0;
            bool upward = true;

            for (int right = size - 1; right >= 1; right -= 2)
            {
                if (right == 6) right = 5;
                for (int step = 0; step < size; step++)
                {
                    int r = upward ? (size - 1 - step) : step;
                    for (int dx = 0; dx < 2; dx++)
                    {
                        int c = right - dx;
                        if (isFunction[r, c]) continue;
                        int rawBit = bitIdx < bits.Count ? bits[bitIdx] : 0;
                        bitIdx++;
                        bool masked = (rawBit == 1) ^ IsMaskDark(mask, r, c);
                        m[r, c] = masked;
                    }
                }
                upward = !upward;
            }
        }

        private static bool IsMaskDark(int mask, int r, int c)
        {
            switch (mask)
            {
                case 0: return ((r + c) % 2) == 0;
                case 1: return (r % 2) == 0;
                case 2: return (c % 3) == 0;
                case 3: return ((r + c) % 3) == 0;
                case 4: return (((r / 2) + (c / 3)) % 2) == 0;
                case 5: return ((r * c) % 2 + (r * c) % 3) == 0;
                case 6: return ((((r * c) % 2) + ((r * c) % 3)) % 2) == 0;
                case 7: return ((((r + c) % 2) + ((r * c) % 3)) % 2) == 0;
                default: return false;
            }
        }

        private static void WriteFormatInfo(bool[,] m, int mask)
        {
            // ECC Level L = 01
            int data = (1 << 3) | (mask & 7);
            int rem = data;
            for (int i = 0; i < 10; i++)
            {
                rem = (rem << 1) ^ (((rem >> 9) & 1) * 0x537);
            }
            int bits = ((data << 10) | rem) ^ 0x5412;
            int size = m.GetLength(0);

            for (int i = 0; i <= 5; i++) m[8, i] = ((bits >> (14 - i)) & 1) == 1;
            m[8, 7] = ((bits >> 8) & 1) == 1;
            m[8, 8] = ((bits >> 7) & 1) == 1;
            m[7, 8] = ((bits >> 6) & 1) == 1;
            for (int i = 9; i < 15; i++) m[14 - i, 8] = ((bits >> (14 - i)) & 1) == 1;

            for (int i = 0; i < 7; i++) m[size - 1 - i, 8] = ((bits >> (14 - i)) & 1) == 1;
            for (int i = 7; i < 15; i++) m[8, size - 15 + i] = ((bits >> (14 - i)) & 1) == 1;
        }

        private static int ComputePenalty(bool[,] m)
        {
            int size = m.GetLength(0);
            int penalty = 0;

            // Rule 1: 5+ consecutive same color in row/col
            for (int r = 0; r < size; r++)
            {
                int run = 1;
                for (int c = 1; c < size; c++)
                {
                    if (m[r, c] == m[r, c - 1])
                    {
                        run++;
                        if (run == 5) penalty += 3;
                        else if (run > 5) penalty += 1;
                    }
                    else
                    {
                        run = 1;
                    }
                }
            }
            for (int c = 0; c < size; c++)
            {
                int run = 1;
                for (int r = 1; r < size; r++)
                {
                    if (m[r, c] == m[r - 1, c])
                    {
                        run++;
                        if (run == 5) penalty += 3;
                        else if (run > 5) penalty += 1;
                    }
                    else
                    {
                        run = 1;
                    }
                }
            }

            // Rule 2: 2x2 blocks
            for (int r = 0; r < size - 1; r++)
            {
                for (int c = 0; c < size - 1; c++)
                {
                    bool v = m[r, c];
                    if (m[r, c + 1] == v && m[r + 1, c] == v && m[r + 1, c + 1] == v)
                    {
                        penalty += 3;
                    }
                }
            }

            // Rule 4: dark ratio balance
            int darkCount = 0;
            for (int r = 0; r < size; r++)
            {
                for (int c = 0; c < size; c++)
                {
                    if (m[r, c]) darkCount++;
                }
            }
            int pct = (darkCount * 100) / (size * size);
            int dev = Math.Abs(pct - 50) / 5;
            penalty += dev * 10;

            return penalty;
        }
    }
}
