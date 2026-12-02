#if !NET5_0_OR_GREATER
namespace System.Runtime.CompilerServices;

/// <summary>net48 目标下为 record 与 init 访问器提供编译器所需的占位类型。</summary>
internal static class IsExternalInit
{
}
#endif
