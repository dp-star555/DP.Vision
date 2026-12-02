using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using DP.Vision.Acquisition.Drivers;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DP.Vision.Acquisition.Tests;

/// <summary>公开的驱动基础库：第三方驱动只引用它就能得到与 Basler、HALCON 相同的设备生命周期规则。</summary>
[TestClass]
public sealed class StreamingDeviceCoreTests
{
    /// <summary>相机只打开一次，单次采集与持续取流共用；布防期间拒绝单次采集，停流后可重新布防。</summary>
    [TestMethod]
    public async Task CameraIsSharedAndModesAreExclusive()
    {
        var log = new List<string>();
        int opened = 0;
        var core = new StreamingDeviceCore<FakeCamera, FakeSession>(
            () => { opened++; return new FakeCamera(log); }, "Vendor", "SN1", "FakeDevice");

        var camera = core.CameraForCapture();
        Assert.AreSame(camera, core.CameraForCapture());

        FakeSession? first = null;
        await core.StartStreamAsync(c => first = new FakeSession(c, log), _ => { });
        Assert.AreSame(camera, first!.Camera);
        Assert.ThrowsExactly<VisionSourceConfigurationException>(() => core.CameraForCapture());
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            async () => await core.StartStreamAsync(c => new FakeSession(c, log), _ => { }));

        first.Stopped = true;
        FakeSession? second = null;
        await core.StartStreamAsync(c => second = new FakeSession(c, log), _ => { });
        Assert.IsTrue(first.Disposed, "重新布防前必须收尾上一次会话。");
        Assert.AreEqual(1, opened);

        await core.DisposeAsync();
        CollectionAssert.AreEqual(new[] { "session", "session", "camera" }, log, "先停流，再关闭相机。");
        Assert.ThrowsExactly<ObjectDisposedException>(() => core.CameraForCapture());
    }

    /// <summary>断线优先报告为设备离线，而不是"正在布防"。</summary>
    [TestMethod]
    public async Task FailedStreamReportsDeviceOffline()
    {
        var core = new StreamingDeviceCore<FakeCamera, FakeSession>(
            () => new FakeCamera(new List<string>()), "Vendor", "SN1", "FakeDevice");
        FakeSession? session = null;
        await core.StartStreamAsync(c => session = new FakeSession(c, new List<string>()), _ => { });
        session!.Failure = "cable";
        Assert.ThrowsExactly<VisionDeviceOfflineException>(() => core.CameraForCapture());
    }

    /// <summary>超时换算为 SDK 需要的正整数毫秒。</summary>
    [TestMethod]
    public void TimeoutIsPositiveWholeMilliseconds()
    {
        Assert.AreEqual(1, StreamingDevices.ToTimeoutMilliseconds(TimeSpan.Zero));
        Assert.AreEqual(2, StreamingDevices.ToTimeoutMilliseconds(TimeSpan.FromTicks(15000)));
        Assert.AreEqual(int.MaxValue, StreamingDevices.ToTimeoutMilliseconds(TimeSpan.MaxValue));
    }

    private sealed class FakeCamera : IDisposable
    {
        private readonly List<string> _log;

        public FakeCamera(List<string> log) => _log = log;

        public void Dispose() => _log.Add("camera");
    }

    private sealed class FakeSession : IStreamingDeviceSession
    {
        private readonly List<string> _log;

        public FakeSession(FakeCamera camera, List<string> log)
        {
            Camera = camera;
            _log = log;
        }

        public FakeCamera Camera { get; }

        public bool Stopped { get; set; }

        public string? Failure { get; set; }

        public bool Disposed { get; private set; }

        public ValueTask DisposeAsync()
        {
            if (!Disposed)
            {
                Disposed = true;
                _log.Add("session");
            }

            return default;
        }
    }
}
