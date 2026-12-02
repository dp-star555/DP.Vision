using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;

namespace DP.Vision;

/// <summary>
/// 进程共享的非托管像素块缓冲池。按精确字节数分桶，空闲块总量受<see cref="IdleLimitBytes"/>限制，
/// 超出时直接释放而不是保留。租出的块内容未定义（不清零），调用方负责写满或显式清零。
/// <para>
/// 目的：视觉流程每帧产生大量同尺寸的中间图，复用已映射的内存可以避免每次重新分配大块内存
/// 带来的缺页、清零开销和托管大对象堆的GC压力。
/// </para>
/// </summary>
internal sealed class PixelMemoryPool
{
    /// <summary>进程共享实例。</summary>
    internal static readonly PixelMemoryPool Shared = new PixelMemoryPool();

    private readonly object _gate = new object();
    private readonly Dictionary<int, Stack<IntPtr>> _idle = new Dictionary<int, Stack<IntPtr>>();
    private long _idleBytes;
    private long _idleLimit = 512L * 1024 * 1024;
    private long _allocatedBytes;

    /// <summary>空闲块最多保留的字节数；设为0即不保留任何空闲块。</summary>
    internal long IdleLimitBytes
    {
        get
        {
            lock (_gate)
            {
                return _idleLimit;
            }
        }
        set
        {
            if (value < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(value));
            }

            lock (_gate)
            {
                _idleLimit = value;
            }

            TrimTo(value);
        }
    }

    /// <summary>当前空闲（可复用）的字节数。</summary>
    internal long IdleBytes => Interlocked.Read(ref _idleBytes);

    /// <summary>池向系统申请且尚未释放的总字节数（租出 + 空闲）。</summary>
    internal long AllocatedBytes => Interlocked.Read(ref _allocatedBytes);

    /// <summary>租一块恰好<paramref name="length"/>字节的内存。</summary>
    /// <param name="length">字节数，大于0。</param>
    /// <returns>首字节地址。</returns>
    internal IntPtr Rent(int length)
    {
        if (length <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(length));
        }

        lock (_gate)
        {
            if (_idle.TryGetValue(length, out var stack) && stack.Count > 0)
            {
                _idleBytes -= length;
                return stack.Pop();
            }
        }

        var pointer = Marshal.AllocHGlobal(length);
        Interlocked.Add(ref _allocatedBytes, length);
        GC.AddMemoryPressure(length);
        return pointer;
    }

    /// <summary>归还；超出空闲上限时直接释放。</summary>
    /// <param name="pointer">租到的地址。</param>
    /// <param name="length">租用时的字节数。</param>
    internal void Return(IntPtr pointer, int length)
    {
        lock (_gate)
        {
            if (_idleBytes + length <= _idleLimit)
            {
                if (!_idle.TryGetValue(length, out var stack))
                {
                    stack = new Stack<IntPtr>();
                    _idle[length] = stack;
                }

                stack.Push(pointer);
                _idleBytes += length;
                return;
            }
        }

        Free(pointer, length);
    }

    /// <summary>泄漏的块由终结器直接释放，不进入空闲表。</summary>
    /// <param name="pointer">地址。</param>
    /// <param name="length">字节数。</param>
    internal void FreeLeaked(IntPtr pointer, int length)
    {
        Free(pointer, length);
    }

    /// <summary>把空闲块释放到不超过<paramref name="limit"/>字节。</summary>
    /// <param name="limit">保留上限。</param>
    internal void TrimTo(long limit)
    {
        var victims = new List<KeyValuePair<IntPtr, int>>();
        lock (_gate)
        {
            foreach (var bucket in _idle)
            {
                while (_idleBytes > limit && bucket.Value.Count > 0)
                {
                    victims.Add(new KeyValuePair<IntPtr, int>(bucket.Value.Pop(), bucket.Key));
                    _idleBytes -= bucket.Key;
                }
            }
        }

        foreach (var victim in victims)
        {
            Free(victim.Key, victim.Value);
        }
    }

    private void Free(IntPtr pointer, int length)
    {
        Marshal.FreeHGlobal(pointer);
        Interlocked.Add(ref _allocatedBytes, -length);
        GC.RemoveMemoryPressure(length);
    }
}
