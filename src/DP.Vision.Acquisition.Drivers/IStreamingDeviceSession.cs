namespace DP.Vision.Acquisition.Drivers;

/// <summary>驱动的持续取流会话在设备生命周期里需要被观察的状态。</summary>
public interface IStreamingDeviceSession : IVisionAcquisitionStream
{
    /// <summary>接收是否已经结束（正常停止或故障结束）。</summary>
    bool Stopped { get; }

    /// <summary>结束原因；正常停止时为空。</summary>
    string? Failure { get; }
}
