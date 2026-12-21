using System;
using System.Collections.Generic;
using BepInEx.Logging;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace OperatorFlatScopes;

internal sealed class ReflexReticleOverlay : IDisposable
{
    private const int Width = 256;
    private static readonly int ReticleBrightness = Shader.PropertyToID("_Reticle_Brightness");
    private readonly ManualLogSource log;
    private readonly Dictionary<int, Entry> textures = new();
    private Texture2D calibratedArtwork;
    private float canvasAtOnePower;
    private bool disposed;

    private sealed class Entry
    {
        public Material Material;
        public Texture Source;
        public Texture2D Overlay;
        public Color Hue;
        public bool Pending;
    }

    public ReflexReticleOverlay(ManualLogSource log) => this.log = log;

    internal float ProjectedHeight(Camera camera, Texture2D artwork, float power)
    {
        if (calibratedArtwork != artwork)
        {
            // Canvas including transparent margins, measured at 1080p / 60 degrees vertical.
            // Use the texture, never the animated window distance or a cached ADS pose.
            canvasAtOnePower = artwork.name switch
            {
                "RETICLE 2" => 36f, // EXPS-3 and HD, 27-28 px ring
                "ROMEO8T_red_dot_reticle_Emission" => 93f, // 114 px ring at 3.25x
                "OKP7 Reticle" => 64f, // 162-172 px span at 3.25x
                _ => 0f
            };
            calibratedArtwork = artwork;
        }
        // Uncalibrated artwork keeps the original fallback until measured.
        if (canvasAtOnePower == 0f)
            return camera.pixelHeight * 0.075f;
        float projection = Mathf.Tan(30f * Mathf.Deg2Rad) / Mathf.Tan(camera.fieldOfView * Mathf.Deg2Rad * 0.5f);
        return camera.pixelHeight * Mathf.Min(0.45f, canvasAtOnePower / 1080f * power * projection);
    }

    public Texture2D Get(MeshRenderer renderer, out bool pending)
    {
        pending = false;
        Material material = renderer != null ? renderer.sharedMaterial : null;
        if (material == null || disposed)
            return null;

        int id = material.GetInstanceID();
        if (!textures.TryGetValue(id, out Entry entry) || entry.Material != material)
        {
            // Unity can reuse a material ID after rebuilding an attachment.
            foreach (var old in textures)
                if (old.Value.Material == null && !old.Value.Pending)
                {
                    if (old.Value.Overlay != null)
                        Object.Destroy(old.Value.Overlay);
                    textures.Remove(old.Key);
                }
            entry = new Entry { Material = material, Source = FindReticleTexture(material) };
            textures[id] = entry;
            if (entry.Source != null && SystemInfo.supportsAsyncGPUReadback)
                RequestOverlay(entry, GetTint(material, entry.Source.name));
        }

        pending = entry.Pending;
        return entry.Overlay;
    }

    internal Color Illumination(HWSReticleBrightness sight)
    {
        Material material = sight?.ReticleRenderer?.sharedMaterial;
        if (material == null || !material.HasProperty(ReticleBrightness) ||
            !textures.TryGetValue(material.GetInstanceID(), out var entry) || entry.Material != material)
            return Color.white;

        float brightness = material.GetFloat(ReticleBrightness);
        if (!float.IsFinite(brightness))
            return Color.white;
        if (brightness <= 0f)
            return Color.clear;

        // The front sight owns the illumination steps. The relay camera can stay at 1 throughout.
        // Native HDR values span orders of magnitude and the first few steps can be nonmonotonic.
        var steps = sight.reticleSettings;
        int index = sight.CurrentBrightnessSetting;
        int normal = sight.DefaultBrightnessSetting;
        float level;
        if (steps != null && steps.Length > 1 && index >= 0 && index < steps.Length &&
            steps[index] != null && Mathf.Approximately(steps[index].ReticleBrightness, brightness))
        {
            level = index / (steps.Length - 1f);
        }
        else
        {
            float reference = steps != null && normal >= 0 && normal < steps.Length
                ? steps[normal]?.ReticleBrightness ?? 1f : 1f;
            level = brightness / (brightness + (float.IsFinite(reference) && reference > 0f ? reference : 1f));
        }

        // Simulate the brightening emitter on an SDR canvas without enlarging or blooming the mask.
        Color color = Color.Lerp(entry.Hue, Color.white, 0.88f * level);
        color.a = Mathf.Lerp(0.6f, 1f, Mathf.Clamp01(level * 1.65f));
        return color;
    }

    private static Texture FindReticleTexture(Material material)
    {
        Texture namedSlot = null;
        foreach (string property in material.GetTexturePropertyNames())
        {
            if (material.GetTexture(property) is not Texture texture || texture == null ||
                texture.width < 16 || texture.height < 16)
                continue;

            if (texture.name.Contains("reticle", StringComparison.OrdinalIgnoreCase))
                return texture;
            if (property.Contains("reticle", StringComparison.OrdinalIgnoreCase))
                namedSlot = texture;
        }
        return namedSlot;
    }

    private static Color32 GetTint(Material material, string textureName)
    {
        foreach (string property in new[] { "_Reticle_Color", "_ReticleColor", "_EmissionColor", "_BaseColor" })
        {
            if (!material.HasProperty(property))
                continue;

            Color color = material.GetColor(property);
            float strongest = Mathf.Max(color.r, Mathf.Max(color.g, color.b));
            float weakest = Mathf.Min(color.r, Mathf.Min(color.g, color.b));
            if (strongest > 0.05f && strongest - weakest > 0.15f)
                return new Color(color.r / strongest, color.g / strongest, color.b / strongest, 1f);
        }

        return textureName.Contains("OKP", StringComparison.OrdinalIgnoreCase)
            ? new Color32(137, 255, 173, 255)
            : new Color32(255, 116, 112, 255);
    }

    private void RequestOverlay(Entry entry, Color32 tint)
    {
        RenderTexture buffer = null;
        try
        {
            buffer = RenderTexture.GetTemporary(Width, Width, 0, GraphicsFormat.R8G8B8A8_UNorm);
            RenderTexture previous = RenderTexture.active;
            try
            {
                Graphics.Blit(entry.Source, buffer);
            }
            finally
            {
                RenderTexture.active = previous;
            }

            RenderTexture pending = buffer;
            var done = DelegateSupport.ConvertDelegate<Il2CppSystem.Action<AsyncGPUReadbackRequest>>(
                new Action<AsyncGPUReadbackRequest>(request => CompleteOverlay(entry, tint, pending, request)));
            entry.Pending = true;
            AsyncGPUReadback.Request(pending, 0, 0, Width, 0, Width, 0, 1, done);
            buffer = null;
        }
        catch (Exception error)
        {
            entry.Pending = false;
            log.LogWarning($"Reflex texture readback unavailable. Keeping the stock sight. {error.Message}");
        }
        finally
        {
            if (buffer != null)
                RenderTexture.ReleaseTemporary(buffer);
        }
    }

    private void CompleteOverlay(Entry entry, Color32 tint, RenderTexture buffer, AsyncGPUReadbackRequest request)
    {
        try
        {
            if (disposed || request.hasError || entry.Source == null || entry.Material == null)
                return;

            var data = request.GetData<Color32>(0);
            if (data.Length != Width * Width)
                return;

            var pixels = new Color32[data.Length];
            for (int i = 0; i < pixels.Length; i++)
                pixels[i] = data[i];

            if (!MaskReticle(pixels, Width, tint))
                return;

            // Keep the source alpha artwork. Recover the emitter hue from the actual lit pixels,
            // including reticles with color baked into the texture instead of a material property.
            Vector3 rgb = Vector3.zero;
            for (int i = 0; i < pixels.Length; i++)
            {
                var p = pixels[i];
                rgb += new Vector3(p.r, p.g, p.b) * p.a;
                pixels[i] = new Color32(255, 255, 255, p.a);
            }
            rgb /= Mathf.Max(1f, Mathf.Max(rgb.x, Mathf.Max(rgb.y, rgb.z)));
            entry.Hue = new Color(rgb.x, rgb.y, rgb.z, 1f);
            var texture = new Texture2D(Width, Width, TextureFormat.RGBA32, false);
            texture.name = entry.Source.name;
            texture.wrapMode = TextureWrapMode.Clamp;
            texture.SetPixels32(new Il2CppStructArray<Color32>(pixels));
            texture.Apply(false, true);
            entry.Overlay = texture;
            log.LogInfo($"Centered reflex overlay prepared from {entry.Source.name}.");
        }
        catch (Exception error)
        {
            log.LogWarning($"Reflex texture could not be converted. Keeping the stock sight. {error.Message}");
        }
        finally
        {
            entry.Pending = false;
            RenderTexture.ReleaseTemporary(buffer);
        }
    }

    internal static bool MaskReticle(Color32[] pixels, int width, Color32 tint)
    {
        int edgeCount = 0;
        int edgeAlpha = 0;
        int edgeLight = 0;
        for (int y = 0; y < width; y++)
        {
            for (int x = 0; x < width; x++)
            {
                if (x > 2 && x < width - 3 && y > 2 && y < width - 3)
                    continue;
                Color32 pixel = pixels[y * width + x];
                edgeCount++;
                edgeAlpha += pixel.a;
                edgeLight += Brightest(pixel);
            }
        }

        bool useAlpha = edgeAlpha / edgeCount < 48;
        bool invertMask = !useAlpha && edgeLight / edgeCount > 128;
        int opaque = 0;
        int centerOpaque = 0;
        int margin = width / 10;
        for (int y = 0; y < width; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int index = y * width + x;
                Color32 pixel = pixels[index];
                int light = Brightest(pixel);
                int mask = useAlpha ? pixel.a : invertMask ? 255 - light : light;
                bool nearCenter = x >= margin && x < width - margin && y >= margin && y < width - margin;
                int alpha = nearCenter ? Math.Clamp((mask - 36) * 2, 0, 255) : 0;
                if (alpha > 100)
                {
                    opaque++;
                    if (Math.Abs(x - width / 2) < width / 6 && Math.Abs(y - width / 2) < width / 6)
                        centerOpaque++;
                }
                int darkest = Math.Min(pixel.r, Math.Min(pixel.g, pixel.b));
                pixels[index] = light - darkest > 25
                    ? new Color32(pixel.r, pixel.g, pixel.b, (byte)alpha)
                    : new Color32(tint.r, tint.g, tint.b, (byte)alpha);
            }
        }

        // Glass and unrelated material textures have much higher coverage than a reticle.
        return opaque > 2 && centerOpaque > 2 && opaque < pixels.Length / 6;
    }

    private static int Brightest(Color32 color) => Math.Max(color.r, Math.Max(color.g, color.b));

    public void Dispose()
    {
        disposed = true;
        foreach (Entry entry in textures.Values)
        {
            if (entry.Overlay != null)
                Object.Destroy(entry.Overlay);
        }
        textures.Clear();
    }
}
