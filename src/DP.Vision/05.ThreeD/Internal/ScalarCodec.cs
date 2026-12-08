using System;
using System.IO;

namespace DP.Vision;

/// <summary>标量类型解析与解码。</summary>
internal static class ScalarCodec
{
    public static EScalarType ParsePly(string name)
    {
        switch (name)
        {
            case "char": case "int8": return EScalarType.Int8;
            case "uchar": case "uint8": return EScalarType.UInt8;
            case "short": case "int16": return EScalarType.Int16;
            case "ushort": case "uint16": return EScalarType.UInt16;
            case "int": case "int32": return EScalarType.Int32;
            case "uint": case "uint32": return EScalarType.UInt32;
            case "float": case "float32": return EScalarType.Float32;
            case "double": case "float64": return EScalarType.Float64;
            default: throw new InvalidDataException("不支持的 PLY 属性类型：" + name);
        }
    }

    public static EScalarType ParsePcd(string type, int size)
    {
        switch (type + size)
        {
            case "I1": return EScalarType.Int8; case "U1": return EScalarType.UInt8;
            case "I2": return EScalarType.Int16; case "U2": return EScalarType.UInt16;
            case "I4": return EScalarType.Int32; case "U4": return EScalarType.UInt32;
            case "F4": return EScalarType.Float32; case "F8": return EScalarType.Float64;
            default: throw new InvalidDataException("不支持的 PCD 字段类型：" + type + size);
        }
    }

    public static int Size(EScalarType t) => t switch
    {
        EScalarType.Int8 or EScalarType.UInt8 => 1,
        EScalarType.Int16 or EScalarType.UInt16 => 2,
        EScalarType.Int32 or EScalarType.UInt32 or EScalarType.Float32 => 4,
        _ => 8,
    };

    /// <summary>解码一个标量；bigEndian 时先翻转字节。</summary>
    public static double Decode(byte[] buffer, int offset, EScalarType t, bool bigEndian)
    {
        int size = Size(t);
        if (bigEndian != !BitConverter.IsLittleEndian && size > 1)
        {
            var tmp = new byte[8];
            for (int i = 0; i < size; i++) tmp[i] = buffer[offset + size - 1 - i];
            buffer = tmp; offset = 0;
        }
        return t switch
        {
            EScalarType.Int8 => (sbyte)buffer[offset],
            EScalarType.UInt8 => buffer[offset],
            EScalarType.Int16 => BitConverter.ToInt16(buffer, offset),
            EScalarType.UInt16 => BitConverter.ToUInt16(buffer, offset),
            EScalarType.Int32 => BitConverter.ToInt32(buffer, offset),
            EScalarType.UInt32 => BitConverter.ToUInt32(buffer, offset),
            EScalarType.Float32 => BitConverter.ToSingle(buffer, offset),
            _ => BitConverter.ToDouble(buffer, offset),
        };
    }

    /// <summary>读取打包颜色（PCD rgb/rgba 字段，0x00RRGGBB 的位模式）。</summary>
    public static uint DecodePackedBits(byte[] buffer, int offset) => BitConverter.ToUInt32(buffer, offset);
}
