namespace DP.Vision.Algorithms;

/// <summary>可独立于一维码算法替换的QR质量接口。</summary>
[VisionCapability("code.qr-quality", VisionDomains.Inspection, "QR印刷检查")]
public interface IQrQualityInspector : IBarcodeQualityInspector { }
