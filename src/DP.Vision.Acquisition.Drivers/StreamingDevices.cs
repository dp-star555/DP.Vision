using System;

namespace DP.Vision.Acquisition.Drivers;

/// <summary>驱动设备适配器共用的小工具。</summary>
public static class StreamingDevices
{
    /// <summary>把请求超时换算为SDK需要的正整数毫秒。</summary>
    /// <param name="timeout">请求超时。</param>
    /// <returns>1至int.MaxValue毫秒。</returns>
    public static int ToTimeoutMilliseconds(TimeSpan timeout)
    {
        return (int)Math.Min(int.MaxValue, Math.Max(1, Math.Ceiling(timeout.TotalMilliseconds)));
    }
}
