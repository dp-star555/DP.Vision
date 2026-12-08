using System;
using System.Collections.Generic;

namespace DP.Vision.Algorithms;

/// <summary>GF(256) 上的 Reed-Solomon 纠错（Berlekamp-Massey + Chien + Forney），码字最高次在前。</summary>
internal sealed class ReedSolomon
{
    /// <summary>Data Matrix：本原多项式 0x12D，生成多项式根 α¹..αⁿ。</summary>
    public static readonly ReedSolomon DataMatrix = new(0x12D, 1);
    /// <summary>QR Code：本原多项式 0x11D，生成多项式根 α⁰..αⁿ⁻¹。</summary>
    public static readonly ReedSolomon Qr = new(0x11D, 0);

    private readonly int[] _exp = new int[512];
    private readonly int[] _log = new int[256];
    private readonly int _firstRoot;

    private ReedSolomon(int primitive, int firstRoot)
    {
        _firstRoot = firstRoot;
        int x = 1;
        for (int i = 0; i < 255; i++)
        {
            _exp[i] = x; _log[x] = i;
            x <<= 1;
            if (x >= 256) x ^= primitive;
        }
        for (int i = 255; i < 512; i++) _exp[i] = _exp[i - 255];
    }

    private int Mul(int a, int b) => a == 0 || b == 0 ? 0 : _exp[_log[a] + _log[b]];

    private int Div(int a, int b) => a == 0 ? 0 : _exp[(_log[a] - _log[b] + 255) % 255];

    private int Power(int e) => _exp[((e % 255) + 255) % 255];

    private bool Syndromes(int[] block, int[] syndromes)
    {
        bool clean = true;
        for (int j = 0; j < syndromes.Length; j++)
        {
            int s = 0, root = Power(j + _firstRoot);
            foreach (int c in block) s = Mul(s, root) ^ c;
            syndromes[j] = s;
            if (s != 0) clean = false;
        }
        return clean;
    }

    /// <summary>就地纠正一块码字（数据在前、纠错码字在后）；返回纠正的码字数，无法纠正时返回 -1 且不改动。</summary>
    public int Correct(int[] block, int ecc)
    {
        int n = block.Length;
        var syndromes = new int[ecc];
        if (Syndromes(block, syndromes)) return 0;

        // Berlekamp-Massey：错误位置多项式 Λ（低次在前）。
        var lambda = new int[ecc + 1]; lambda[0] = 1;
        var previous = new int[ecc + 1]; previous[0] = 1;
        int length = 0, shift = 1, lastDiscrepancy = 1;
        for (int k = 0; k < ecc; k++)
        {
            int d = syndromes[k];
            for (int i = 1; i <= length; i++) d ^= Mul(lambda[i], syndromes[k - i]);
            if (d == 0) { shift++; continue; }
            var copy = (int[])lambda.Clone();
            int factor = Div(d, lastDiscrepancy);
            for (int i = 0; i + shift <= ecc; i++) lambda[i + shift] ^= Mul(factor, previous[i]);
            if (2 * length <= k) { length = k + 1 - length; previous = copy; lastDiscrepancy = d; shift = 1; }
            else shift++;
        }
        if (length == 0 || 2 * length > ecc) return -1;

        // Chien：位置 p（自末尾起第 e 个）对应 X = α^e，Λ(X⁻¹) = 0。
        var positions = new List<int>();
        for (int e = 0; e < n; e++)
        {
            int inverse = Power(-e), value = 0;
            for (int i = length; i >= 0; i--) value = Mul(value, inverse) ^ lambda[i];
            if (value == 0) positions.Add(e);
        }
        if (positions.Count != length) return -1;

        // Forney：Ω = S·Λ mod x^ecc，误差值 = X^(1-b)·Ω(X⁻¹)/Λ'(X⁻¹)。
        var omega = new int[ecc];
        for (int i = 0; i < ecc; i++)
            for (int j = 0; j <= Math.Min(i, length); j++) omega[i] ^= Mul(syndromes[i - j], lambda[j]);
        var fixedBlock = (int[])block.Clone();
        foreach (int e in positions)
        {
            int inverse = Power(-e), numerator = 0, derivative = 0;
            for (int i = ecc - 1; i >= 0; i--) numerator = Mul(numerator, inverse) ^ omega[i];
            for (int i = 1; i <= length; i += 2) derivative ^= Mul(lambda[i], Power(-e * (i - 1)));
            if (derivative == 0) return -1;
            fixedBlock[n - 1 - e] ^= Mul(Div(numerator, derivative), Power(e * (1 - _firstRoot)));
        }
        // 复查伴随式，防止误纠。
        if (!Syndromes(fixedBlock, syndromes)) return -1;
        Array.Copy(fixedBlock, block, n);
        return positions.Count;
    }
}
