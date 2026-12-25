using System.Globalization;
using RimLens.Core.Models;

namespace RimLens.Core.Xml;

public static class XmlValueParser
{
    public static bool TryParseDouble(string? raw, out double value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(raw))
            return false;
        return double.TryParse(raw.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value);
    }

    public static bool TryParseVec2(string? raw, out Vec2 value)
    {
        value = Vec2.One;
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        var trimmed = raw.Trim().Trim('(', ')');
        var parts = trimmed.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 1 && TryParseDouble(parts[0], out var uniform))
        {
            value = new Vec2(uniform, uniform);
            return true;
        }
        if (parts.Length >= 2 &&
            TryParseDouble(parts[0], out var x) &&
            TryParseDouble(parts[1], out var y))
        {
            value = new Vec2(x, y);
            return true;
        }
        return false;
    }

    public static bool TryParseVec3(string? raw, out Vec3 value)
    {
        value = Vec3.Zero;
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        var trimmed = raw.Trim().Trim('(', ')');
        var parts = trimmed.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 3 &&
            TryParseDouble(parts[0], out var x) &&
            TryParseDouble(parts[1], out var y) &&
            TryParseDouble(parts[2], out var z))
        {
            value = new Vec3(x, y, z);
            return true;
        }
        if (parts.Length == 2 &&
            TryParseDouble(parts[0], out var x2) &&
            TryParseDouble(parts[1], out var z2))
        {
            value = new Vec3(x2, 0, z2);
            return true;
        }
        return false;
    }

    public static string FormatDouble(double value) =>
        value.ToString("0.###", CultureInfo.InvariantCulture);

    public static string FormatVec2(Vec2 v) =>
        Math.Abs(v.X - v.Y) < 0.0005
            ? FormatDouble(v.X)
            : $"({FormatDouble(v.X)}, {FormatDouble(v.Y)})";

    public static string FormatVec3(Vec3 v) =>
        $"({FormatDouble(v.X)}, {FormatDouble(v.Y)}, {FormatDouble(v.Z)})";
}
