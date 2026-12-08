namespace DP.Vision;

/// <summary>点云文件格式。</summary>
public enum EPointCloudFileFormat
{
    /// <summary>按扩展名判断：.ply、.pcd、.xyz/.txt/.csv/.asc/.pts。</summary>
    Auto,
    /// <summary>斯坦福 PLY（ascii、binary_little_endian、binary_big_endian）。</summary>
    Ply,
    /// <summary>PCL 的 PCD（ascii、binary、binary_compressed），保留 WIDTH/HEIGHT 有序结构。</summary>
    Pcd,
    /// <summary>每行一个点的文本：x y z [强度]，分隔符为空格、制表符、逗号或分号。</summary>
    Xyz,
}
