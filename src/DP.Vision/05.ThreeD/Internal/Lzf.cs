using System.IO;

namespace DP.Vision;

/// <summary>LZF 解压（PCD binary_compressed 使用的算法）。</summary>
internal static class Lzf
{
    public static void Decompress(byte[] input, int inputLength, byte[] output, int outputLength)
    {
        int ip = 0, op = 0;
        while (ip < inputLength)
        {
            int ctrl = input[ip++];
            if (ctrl < 32)
            {
                int len = ctrl + 1;
                if (op + len > outputLength || ip + len > inputLength) throw new InvalidDataException("PCD 压缩数据损坏。");
                System.Buffer.BlockCopy(input, ip, output, op, len);
                ip += len; op += len;
            }
            else
            {
                int len = ctrl >> 5;
                int back = op - ((ctrl & 0x1f) << 8) - 1;
                if (len == 7) { if (ip >= inputLength) throw new InvalidDataException("PCD 压缩数据损坏。"); len += input[ip++]; }
                if (ip >= inputLength) throw new InvalidDataException("PCD 压缩数据损坏。");
                back -= input[ip++];
                len += 2;
                if (back < 0 || op + len > outputLength) throw new InvalidDataException("PCD 压缩数据损坏。");
                for (int i = 0; i < len; i++) output[op++] = output[back++];
            }
        }
        if (op != outputLength) throw new InvalidDataException("PCD 压缩数据长度不符。");
    }
}
