using System;

namespace OperatorFlatScopes;

public static class ScopeProjection
{
    public static float MagnifiedFov(float adsFov, float magnification)
    {
        const double radiansPerHalfDegree = Math.PI / 360.0;
        if (!float.IsFinite(adsFov) || adsFov <= 0 || adsFov >= 180 ||
            !float.IsFinite(magnification) || magnification < 1)
        {
            return float.NaN;
        }

        return (float)(Math.Atan(Math.Tan(adsFov * radiansPerHalfDegree) / magnification) /
            radiansPerHalfDegree);
    }

    internal static float SensorFov(float stock, float aspect, float lensHeight, bool thermal)
    {
        if (!(aspect > 0f && lensHeight >= 0.05f && lensHeight <= 2.5f))
            return float.NaN;
        // A circular lens must cover the screen diagonal. Allow room for the REAP's dark edge.
        float diameter = MathF.Sqrt(1f + aspect * aspect) * (thermal ? 1.15f : 1.05f);
        return MagnifiedFov(stock, diameter / lensHeight);
    }

    public static bool UsesStockDisplay(string opticName) =>
        string.IsNullOrWhiteSpace(opticName) ||
        opticName.Contains("REAP", StringComparison.OrdinalIgnoreCase) ||
        opticName.Contains("PVS", StringComparison.OrdinalIgnoreCase) ||
        opticName.Contains("NVG", StringComparison.OrdinalIgnoreCase) ||
        opticName.Contains("ECOTI", StringComparison.OrdinalIgnoreCase) ||
        opticName.Contains("nightvision", StringComparison.OrdinalIgnoreCase) ||
        opticName.Contains("night-vision", StringComparison.OrdinalIgnoreCase) ||
        opticName.Contains("thermal", StringComparison.OrdinalIgnoreCase) ||
        opticName.Contains("digital", StringComparison.OrdinalIgnoreCase) ||
        opticName.Contains("night vision", StringComparison.OrdinalIgnoreCase);

    internal static float ReticleHeightFraction(float opticScale, bool variableZoom)
    {
        float fullZoomHeight = Math.Clamp(0.95f * opticScale, 0.22f, 0.86f);
        // Full-width reticle textures need a compact reference and enough pixels for the aiming marks.
        return variableZoom ? Math.Clamp(fullZoomHeight * 0.65f, 0.16f, 0.24f) : fullZoomHeight;
    }
}
