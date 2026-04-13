using System;
using System.Runtime.InteropServices;
using System.Text.Json.Serialization;

namespace MonitorPrivacyGuard.Models;

[StructLayout(LayoutKind.Sequential)]
[method: JsonConstructor]
public readonly struct NativeRect(int left, int top, int right, int bottom) : IEquatable<NativeRect>
{
    public int Left { get; } = left;

    public int Top { get; } = top;

    public int Right { get; } = right;

    public int Bottom { get; } = bottom;

    public int Width => Math.Max(0, Right - Left);

    public int Height => Math.Max(0, Bottom - Top);

    public bool IsEmpty => Width <= 0 || Height <= 0;

    public static NativeRect Empty { get; } = new(0, 0, 0, 0);

    public static NativeRect Intersect(NativeRect first, NativeRect second)
    {
        int left = Math.Max(first.Left, second.Left);
        int top = Math.Max(first.Top, second.Top);
        int right = Math.Min(first.Right, second.Right);
        int bottom = Math.Min(first.Bottom, second.Bottom);

        if (right <= left || bottom <= top)
        {
            return Empty;
        }

        return new NativeRect(left, top, right, bottom);
    }

    public bool Equals(NativeRect other)
    {
        return Left == other.Left
            && Top == other.Top
            && Right == other.Right
            && Bottom == other.Bottom;
    }

    public override bool Equals(object? obj)
    {
        return obj is NativeRect other && Equals(other);
    }

    public override int GetHashCode()
    {
        return HashCode.Combine(Left, Top, Right, Bottom);
    }

    public override string ToString()
    {
        return $"{Left},{Top},{Width}x{Height}";
    }

    public static bool operator ==(NativeRect left, NativeRect right)
    {
        return left.Equals(right);
    }

    public static bool operator !=(NativeRect left, NativeRect right)
    {
        return !left.Equals(right);
    }
}
