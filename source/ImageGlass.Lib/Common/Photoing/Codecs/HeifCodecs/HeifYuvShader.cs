/*
ImageGlass - A Fast, Seamless Photo Viewer
Copyright (C) 2010 - 2027 DUONG DIEU PHAP
Project homepage: https://imageglass.org

This program is free software: you can redistribute it and/or modify
it under the terms of the GNU General Public License as published by
the Free Software Foundation, either version 3 of the License, or
(at your option) any later version.

This program is distributed in the hope that it will be useful,
but WITHOUT ANY WARRANTY; without even the implied warranty of
MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
GNU General Public License for more details.

You should have received a copy of the GNU General Public License
along with this program.  If not, see <https://www.gnu.org/licenses/>.
*/
using SkiaSharp;
using System;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;

namespace ImageGlass.Common.Photoing;

/// <summary>
/// Zero-CPU-conversion YUV planar texture carrier + Skia SkSL (<see cref="SKRuntimeEffect"/>)
/// GPU color-conversion renderer for HEIC / HEIF / HIF images.
/// </summary>
internal static class HeifYuvShader
{
    private const string SkslSource = @"
uniform shader yTex;
uniform shader cbTex;
uniform shader crTex;
uniform float2 uvScale;

half4 main(float2 coord) {
    half y  = yTex.eval(coord).a;
    float2 cCoord = coord * uvScale;
    half cb = cbTex.eval(cCoord).a - 0.5;
    half cr = crTex.eval(cCoord).a - 0.5;

    half r = clamp(y + 1.402 * cr, 0.0, 1.0);
    half g = clamp(y - 0.344136 * cb - 0.714136 * cr, 0.0, 1.0);
    half b = clamp(y + 1.772 * cb, 0.0, 1.0);
    return half4(r, g, b, 1.0);
}
";

    private static readonly Lazy<SKRuntimeEffect?> _effect = new(() =>
    {
        var compiled = SKRuntimeEffect.CreateShader(SkslSource, out var errors);
        if (compiled is null)
        {
            System.Diagnostics.Debug.WriteLine($"❌ HeifYuvShader SkSL compile error: {errors}");
        }
        return compiled;
    });

    private static readonly ConditionalWeakTable<SKImage, YuvPlaneSet> _table = new();

    /// <summary>
    /// Gets whether the SkSL YUV runtime effect compiled successfully.
    /// </summary>
    public static bool IsSupported => _effect.Value is not null;


    internal sealed class YuvPlaneSet(SKImage cbImage, SKImage crImage, int yWidth, int yHeight, int cbWidth, int cbHeight, SKColorSpace? colorSpace)
    {
        public SKImage CbImage { get; } = cbImage;
        public SKImage CrImage { get; } = crImage;
        public int YWidth { get; } = yWidth;
        public int YHeight { get; } = yHeight;
        public int CbWidth { get; } = cbWidth;
        public int CbHeight { get; } = crImage != null ? cbHeight : 0;
        public SKColorSpace? ColorSpace { get; } = colorSpace;
    }


    /// <summary>
    /// Wraps 3 native 8-bit planar buffers (<paramref name="yPtr"/>, <paramref name="cbPtr"/>, <paramref name="crPtr"/>)
    /// into a root <see cref="SKImage"/> (Y plane, exact dimensions <c>yWidth x yHeight</c>) with attached Cb/Cr planes.
    /// Ownership of all 3 native pointers is transferred to the returned <see cref="SKImage"/>.
    /// </summary>
    public static unsafe SKImage WrapYuvPlanes(
        byte* yPtr, int yWidth, int yHeight,
        byte* cbPtr, byte* crPtr, int cbWidth, int cbHeight,
        SKColorSpace? colorSpace)
    {
        int yBytes = checked(yWidth * yHeight);
        int cBytes = checked(cbWidth * cbHeight);
        long totalBytes = (long)yBytes + cBytes + cBytes;

        SKImage? cbImg = null;
        SKImage? crImg = null;
        SKData? yData = null;

        var rootState = new RootYuvReleaseState(totalBytes);
        GC.AddMemoryPressure(totalBytes);

        try
        {
            cbImg = CreateAlpha8Plane(cbPtr, cbWidth, cbHeight, cBytes);
            cbPtr = null; // owned by cbImg now

            crImg = CreateAlpha8Plane(crPtr, cbWidth, cbHeight, cBytes);
            crPtr = null; // owned by crImg now

            rootState.CbImage = cbImg;
            rootState.CrImage = crImg;

            var yInfo = new SKImageInfo(yWidth, yHeight, SKColorType.Alpha8, SKAlphaType.Premul);
            yData = SKData.Create((nint)yPtr, yBytes, ReleaseRootPlane, rootState);
            yPtr = null; // owned by yData now

            var yImg = SKImage.FromPixels(yInfo, yData, yWidth)
                ?? throw new InvalidDataException("SKImage.FromPixels failed for Y plane.");
            yData.Dispose(); // SKImage holds ref on SKData

            _table.Add(yImg, new YuvPlaneSet(cbImg, crImg, yWidth, yHeight, cbWidth, cbHeight, colorSpace));
            return yImg;
        }
        catch
        {
            yData?.Dispose();
            if (yPtr != null) NativeMemory.Free(yPtr);
            if (cbPtr != null) NativeMemory.Free(cbPtr);
            if (crPtr != null) NativeMemory.Free(crPtr);
            cbImg?.Dispose();
            crImg?.Dispose();
            rootState.ReleasePressure();
            throw;
        }
    }


    private static unsafe SKImage CreateAlpha8Plane(byte* ptr, int width, int height, int byteCount)
    {
        var info = new SKImageInfo(width, height, SKColorType.Alpha8, SKAlphaType.Premul);
        SKData? data = null;
        try
        {
            data = SKData.Create((nint)ptr, byteCount, ReleaseSubPlane, null);
            var img = SKImage.FromPixels(info, data, width)
                ?? throw new InvalidDataException("SKImage.FromPixels failed for chroma plane.");
            data.Dispose();
            return img;
        }
        catch
        {
            if (data is not null) data.Dispose();
            else NativeMemory.Free(ptr);
            throw;
        }
    }


    public static bool IsYuvImage(SKImage? image)
    {
        return image is not null && _table.TryGetValue(image, out _);
    }


    /// <summary>
    /// Draws a YUV-tagged <see cref="SKImage"/> directly onto <paramref name="canvas"/> using the SkSL shader.
    /// Returns <c>false</c> if <paramref name="image"/> is a regular RGB/BGRA image.
    /// </summary>
    public static bool TryDraw(
        SKCanvas canvas,
        SKImage? image,
        SKRect srcRect,
        SKRect destRect,
        SKSamplingOptions sampling)
    {
        if (image is null || !_table.TryGetValue(image, out var planes))
            return false;

        var effect = _effect.Value;
        if (effect is null || srcRect.Width <= 0 || srcRect.Height <= 0 || destRect.Width <= 0 || destRect.Height <= 0)
            return false;

        float scaleX = destRect.Width / srcRect.Width;
        float scaleY = destRect.Height / srcRect.Height;
        var localMatrix = SKMatrix.CreateScaleTranslation(
            scaleX,
            scaleY,
            destRect.Left - srcRect.Left * scaleX,
            destRect.Top - srcRect.Top * scaleY);

        var chromaSampling = new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None);

        using var yShader = image.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp, sampling);
        using var cbShader = planes.CbImage.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp, chromaSampling);
        using var crShader = planes.CrImage.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp, chromaSampling);

        using var uniforms = new SKRuntimeEffectUniforms(effect);
        uniforms["uvScale"] = new[]
        {
            (float)planes.CbWidth / planes.YWidth,
            (float)planes.CbHeight / planes.YHeight,
        };

        using var children = new SKRuntimeEffectChildren(effect);
        children["yTex"] = yShader;
        children["cbTex"] = cbShader;
        children["crTex"] = crShader;

        using var shader = effect.ToShader(uniforms, children, localMatrix);
        using var paint = new SKPaint { Shader = shader, IsAntialias = true };

        canvas.DrawRect(destRect, paint);
        return true;
    }


    /// <summary>
    /// Materializes a YUV-tagged <see cref="SKImage"/> into a standard <c>Bgra8888</c> <see cref="SKImage"/>
    /// when CPU pixel edits (rotate, invert, channel filter, save) are requested.
    /// </summary>
    public static SKImage MaterializeBgra(SKImage image)
    {
        if (!_table.TryGetValue(image, out var planes))
            return image;

        var info = new SKImageInfo(planes.YWidth, planes.YHeight, SKColorType.Bgra8888, SKAlphaType.Opaque);
        if (planes.ColorSpace is not null)
        {
            info = info.WithColorSpace(planes.ColorSpace);
        }

        using var surface = SKSurface.Create(info);
        if (surface is null) return image;

        var rect = new SKRect(0, 0, planes.YWidth, planes.YHeight);
        TryDraw(surface.Canvas, image, rect, rect, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None));
        return surface.Snapshot();
    }


    private static unsafe void ReleaseSubPlane(nint address, object? _)
    {
        if (address != 0)
        {
            NativeMemory.Free((void*)address);
        }
    }


    private static unsafe void ReleaseRootPlane(nint address, object? context)
    {
        if (address != 0)
        {
            NativeMemory.Free((void*)address);
        }

        if (context is RootYuvReleaseState state)
        {
            state.DisposeChildrenAndPressure();
        }
    }


    private sealed class RootYuvReleaseState(long totalBytes)
    {
        private long _totalBytes = totalBytes;
        public SKImage? CbImage;
        public SKImage? CrImage;

        public void DisposeChildrenAndPressure()
        {
            Interlocked.Exchange(ref CbImage, null)?.Dispose();
            Interlocked.Exchange(ref CrImage, null)?.Dispose();
            ReleasePressure();
        }

        public void ReleasePressure()
        {
            var bytes = Interlocked.Exchange(ref _totalBytes, 0);
            if (bytes > 0)
            {
                GC.RemoveMemoryPressure(bytes);
            }
        }
    }
}
