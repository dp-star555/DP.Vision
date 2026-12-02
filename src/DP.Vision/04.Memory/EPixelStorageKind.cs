namespace DP.Vision;

/// <summary>图像像素所在内存的来源，用于内存统计与泄漏诊断。</summary>
public enum EPixelStorageKind
{
    /// <summary>托管 <c>byte[]</c>；借给原生引擎时按需固定（pin）。</summary>
    Managed,

    /// <summary>从共享非托管缓冲池租用的内存，释放时归还缓冲池。</summary>
    Pooled,

    /// <summary>接管的外部原生内存（如 HALCON HImage、OpenCV Mat），释放时调用原主人的释放方法。</summary>
    Foreign,
}
