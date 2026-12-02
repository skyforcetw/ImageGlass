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
using ImageGlass.Common.Localization;
using ImageGlass.Common.Types;
using SkiaSharp;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using static ImageGlass.Common.Photoing.LibHeifNative;

namespace ImageGlass.Common.Photoing;

/// <summary>
/// High-performance native libheif codec for .heic, .heif, and .hif files.
/// Supports:
/// 1. FFmpeg AVX2 multi-threaded vs libde265 runtime backend selection
/// 2. NVMe local Stage 1 preview disk cache (<see cref="HeifPreviewDiskCache"/>)
/// 3. Zero-CPU-conversion SkSL GPU YUV shader (<see cref="HeifYuvShader"/>) + parallel plane extraction
/// </summary>
public sealed class HeifCodec : PhDisposable, ICodec
{
    private static readonly string[] _supportedExtensions = [".heic", ".heif", ".hif"];
    private static readonly nint _ffmpegIdPtr = AllocPinnedAscii("ffmpeg");
    private static readonly nint _libde265IdPtr = AllocPinnedAscii("libde265");

    static HeifCodec()
    {
        try
        {
            heif_init(0);
        }
        catch
        {
            // Handled via DllNotFoundException in LoadMetadataCore / DecodeCore
        }
    }

    private static unsafe nint AllocPinnedAscii(string value)
    {
        var bytes = Encoding.ASCII.GetBytes(value + "\0");
        var ptr = (byte*)NativeMemory.Alloc((nuint)bytes.Length);
        bytes.CopyTo(new Span<byte>(ptr, bytes.Length));
        return (nint)ptr;
    }

    /// <inheritdoc/>
    public string CodecId { get; } = "libheif";

    /// <inheritdoc/>
    public string CodecName { get; } = "libheif (FFmpeg/Native)";

    /// <inheritdoc/>
    public int MetadataPriority { get; } = 150;

    /// <inheritdoc/>
    public int DecodePriority { get; } = 150;

    /// <inheritdoc/>
    public int EncodePriority { get; } = 0;

    /// <inheritdoc/>
    public IReadOnlyList<string> DecodingExtensions => _supportedExtensions;

    /// <inheritdoc/>
    public bool SupportsEncoding { get; } = false;

    /// <inheritdoc/>
    public IReadOnlyList<string> EncodingExtensions => [];


    private static bool IsHeifExtension(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return false;
        var ext = Path.GetExtension(filePath);
        return ext.Equals(".heic", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".heif", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".hif", StringComparison.OrdinalIgnoreCase);
    }


    /// <summary>
    /// Reads the embedded EXIF block on-demand via MagickImage.Ping (zero overhead during fast browsing).
    /// </summary>
    public static (ImageMagick.IExifProfile? Profile, string Reason) ReadExifProfileOnDemand(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            return (null, Core.Lang[LangId.Menu_HeifAccel_ExifFileNotFound]);

        try
        {
            using var magick = new ImageMagick.MagickImage();
            magick.Ping(filePath);
            var profile = magick.GetExifProfile();
            return profile is not null
                ? (profile, "OK")
                : (null, Core.Lang[LangId.Menu_HeifAccel_ExifNoData]);
        }
        catch (Exception ex)
        {
            return (null, string.Format(Core.Lang[LangId.Menu_HeifAccel_ExifException], ex.Message));
        }
    }


    /// <inheritdoc/>
    public bool CanLoadMetadata(string filePath)
    {
        return HeifAccelOptions.Backend != HeifDecoderBackend.MagickFallback
            && IsHeifExtension(filePath);
    }


    /// <inheritdoc/>
    public Task<PhotoMetadata> LoadMetadataAsync(string filePath,
        PhotoReadOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        return Task.Run(() => LoadMetadataCore(filePath, cancellationToken), cancellationToken);
    }


    private static unsafe PhotoMetadata LoadMetadataCore(string filePath, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();

        if (HeifAccelOptions.Backend == HeifDecoderBackend.MagickFallback)
        {
            throw new CodecDeclinedException("HeifAccelOptions set to MagickFallback.");
        }

        nint ctx = 0;
        nint handle = 0;
        try
        {
            ctx = heif_context_alloc();
            if (ctx == 0)
                throw new CodecDeclinedException($"libheif: heif_context_alloc returned null ({filePath}).");

            var err = heif_context_read_from_file(ctx, filePath, 0);
            if (err.code != 0)
                throw new CodecDeclinedException($"libheif: heif_context_read_from_file failed ({err.code}) for {filePath}.");

            err = heif_context_get_primary_image_handle(ctx, out handle);
            if (err.code != 0 || handle == 0)
                throw new CodecDeclinedException($"libheif: heif_context_get_primary_image_handle failed ({err.code}) for {filePath}.");

            var width = heif_image_handle_get_width(handle);
            var height = heif_image_handle_get_height(handle);
            if (width <= 0 || height <= 0)
                throw new CodecDeclinedException($"libheif: invalid image dimensions for {filePath}.");

            var metadata = new PhotoMetadata
            {
                FilePath = filePath,
                Width = (uint)width,
                Height = (uint)height,
                FrameCount = 1,
                HasAlpha = heif_image_handle_has_alpha_channel(handle) != 0,
                Orientation = SKEncodedOrigin.TopLeft,
            };

            // Read embedded ICC profile (Display P3, etc.)
            var profileType = heif_image_handle_get_color_profile_type(handle);
            if (profileType == heif_color_profile_type.heif_color_profile_type_rICC
                || profileType == heif_color_profile_type.heif_color_profile_type_prof)
            {
                var iccSize = (int)heif_image_handle_get_raw_color_profile_size(handle);
                if (iccSize > 0)
                {
                    var iccBytes = new byte[iccSize];
                    fixed (byte* pIcc = iccBytes)
                    {
                        var iccErr = heif_image_handle_get_raw_color_profile(handle, pIcc);
                        if (iccErr.code == 0)
                        {
                            metadata.SkiaColorSpace = SKColorSpace.CreateIcc(iccBytes);
                        }
                    }
                }
            }

            // Read CICP / nclx for HDR detection (PQ = 16, HLG = 18)
            var nclxErr = heif_image_handle_get_nclx_color_profile(handle, out var nclxPtr);
            if (nclxErr.code == 0 && nclxPtr != 0)
            {
                try
                {
                    var nclx = *(heif_color_profile_nclx*)nclxPtr;
                    if (metadata.SkiaColorSpace is null && (nclx.transfer_characteristics == 16 || nclx.transfer_characteristics == 18))
                    {
                        metadata.SkiaColorSpace = nclx.transfer_characteristics == 16
                            ? SKColorSpace.CreateRgb(SKColorSpaceTransferFn.Pq, SKColorSpaceXyz.Rec2020)
                            : SKColorSpace.CreateRgb(SKColorSpaceTransferFn.Hlg, SKColorSpaceXyz.Rec2020);
                    }
                }
                finally
                {
                    heif_nclx_color_profile_free(nclxPtr);
                }
            }

            return metadata;
        }
        catch (DllNotFoundException)
        {
            throw new CodecDeclinedException($"libheif.dll not found for {filePath}.");
        }
        finally
        {
            if (handle != 0) heif_image_handle_release(handle);
            if (ctx != 0) heif_context_free(ctx);
        }
    }


    /// <inheritdoc/>
    public bool CanDecode(PhotoMetadata metadata, CodecSelectionContext context)
    {
        return HeifAccelOptions.Backend != HeifDecoderBackend.MagickFallback
            && IsHeifExtension(metadata?.FilePath);
    }


    /// <inheritdoc/>
    public bool CanEncode(string filePath, CodecEncodeContext context) => false;

    /// <inheritdoc/>
    public Task<CodecEncodeResult> EncodeAsync(CodecEncodeRequest request, CancellationToken cancellationToken = default)
        => throw new NotSupportedException("HeifCodec is decode-only.");

    /// <inheritdoc/>
    public bool CanEncodeMultiFrame(string filePath, CodecEncodeContext context) => false;

    /// <inheritdoc/>
    public Task<CodecEncodeResult> EncodeMultiFrameAsync(CodecMultiFrameEncodeRequest request, CancellationToken cancellationToken = default)
        => throw new NotSupportedException("HeifCodec is decode-only.");


    /// <inheritdoc/>
    public Task<CodecDecodeResult> DecodeAsync(PhotoMetadata metadata,
        PhotoReadOptions options,
        CodecSelectionContext context,
        CancellationToken cancellationToken = default)
    {
        return Task.Run(() => DecodeCore(metadata, options, cancellationToken), cancellationToken);
    }


    private static unsafe CodecDecodeResult DecodeCore(
        PhotoMetadata metadata,
        PhotoReadOptions options,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();

        var backend = HeifAccelOptions.Backend;
        if (backend == HeifDecoderBackend.MagickFallback)
        {
            throw new CodecDeclinedException("HeifAccelOptions set to MagickFallback.");
        }

        var sw = Stopwatch.StartNew();
        var filePath = metadata.FilePath;
        bool useGpuYuv = HeifAccelOptions.EnableGpuYuvShader && HeifYuvShader.IsSupported;
        string renderTag = useGpuYuv ? "SkSL" : "CPU";
        string backendTag = backend == HeifDecoderBackend.FFmpeg ? "FFmpeg" : "libde265";

        // 1. Check NVMe Stage 1 PreviewDiskCache first!
        if (options.Height > 0 && !metadata.HasAlpha)
        {
            if (HeifPreviewDiskCache.TryLoad(filePath, options.Height, metadata.SkiaColorSpace, out var cachedImg, out var cachedStep)
                && cachedImg is not null)
            {
                sw.Stop();
                HeifAccelOptions.RecordTelemetry(filePath, $"[NVMe+{renderTag} | {sw.ElapsedMilliseconds}ms]");
                return new CodecDecodeResult
                {
                    CodecId = "libheif",
                    ContentKind = CodecContentKind.StaticRaster,
                    SingleFrame = cachedImg,
                    Size = new Avalonia.Size(cachedImg.Width, cachedImg.Height),
                    DecodeScale = 1.0 / cachedStep,
                    IsHdr = metadata.IsHdr,
                    HasEmbeddedColorProfile = metadata.SkiaColorSpace is not null,
                };
            }
        }

        nint ctx = 0;
        nint handle = 0;
        nint img = 0;
        nint decOpts = 0;

        try
        {
            ctx = heif_context_alloc();
            if (ctx == 0)
                throw new CodecDeclinedException($"libheif: heif_context_alloc returned null ({filePath}).");

            heif_context_set_max_decoding_threads(ctx, Math.Clamp(Environment.ProcessorCount / 2, 2, 8));

            var err = heif_context_read_from_file(ctx, filePath, 0);
            if (err.code != 0)
                throw new CodecDeclinedException($"libheif: heif_context_read_from_file failed ({err.code}) for {filePath}.");

            err = heif_context_get_primary_image_handle(ctx, out handle);
            if (err.code != 0 || handle == 0)
                throw new CodecDeclinedException($"libheif: heif_context_get_primary_image_handle failed ({err.code}) for {filePath}.");

            var srcWidth = heif_image_handle_get_width(handle);
            var srcHeight = heif_image_handle_get_height(handle);
            if (srcWidth <= 0 || srcHeight <= 0)
                throw new CodecDeclinedException($"libheif: invalid image dimensions for {filePath}.");

            var hasAlpha = heif_image_handle_has_alpha_channel(handle) != 0;

            decOpts = heif_decoding_options_alloc();
            if (decOpts != 0)
            {
                var pOpts = (heif_decoding_options_prefix*)decOpts;
                pOpts->decoder_id = backend == HeifDecoderBackend.FFmpeg ? _ffmpegIdPtr : _libde265IdPtr;
            }

            // Stage 1: Downsampled YCbCr -> SkSL GPU Shader or Parallel BGRA + NVMe Disk Cache save
            if (options.Height > 0 && !hasAlpha)
            {
                int step = 1;
                while (srcHeight / (step * 2) >= options.Height)
                {
                    step *= 2;
                }

                err = heif_decode_image(
                    handle,
                    out img,
                    heif_colorspace.heif_colorspace_undefined,
                    heif_chroma.heif_chroma_undefined,
                    decOpts);

                if (err.code == 0 && img != 0)
                {
                    var bpp = heif_image_get_bits_per_pixel_range(img, heif_channel.heif_channel_Y);
                    if (bpp >= 8 && bpp <= 16)
                    {
                        var skImage = DecodeYuvPlanesToImage(
                            img, step, bpp, useGpuYuv,
                            filePath, options.Height, metadata.SkiaColorSpace);

                        if (skImage is not null)
                        {
                            sw.Stop();
                            HeifAccelOptions.RecordTelemetry(filePath, $"[{backendTag}+{renderTag} | Stage1 {sw.ElapsedMilliseconds}ms]");
                            return new CodecDecodeResult
                            {
                                CodecId = "libheif",
                                ContentKind = CodecContentKind.StaticRaster,
                                SingleFrame = skImage,
                                Size = new Avalonia.Size(skImage.Width, skImage.Height),
                                DecodeScale = 1.0 / step,
                                IsHdr = metadata.IsHdr,
                                HasEmbeddedColorProfile = metadata.SkiaColorSpace is not null,
                            };
                        }
                    }

                    heif_image_release(img);
                    img = 0;
                }
            }

            // Stage 2 (or Stage 1 fallback): Full-resolution decode
            token.ThrowIfCancellationRequested();

            err = heif_decode_image(
                handle,
                out img,
                heif_colorspace.heif_colorspace_undefined,
                heif_chroma.heif_chroma_undefined,
                decOpts);

            if (err.code != 0 || img == 0)
            {
                var msg = Marshal.PtrToStringUTF8(err.message) ?? "unknown";
                throw new CodecDeclinedException($"libheif: heif_decode_image failed ({err.code}/{err.subcode}: {msg}) for {filePath}.");
            }

            SKImage? fullSkImage = null;
            if (!hasAlpha)
            {
                var fullBpp = heif_image_get_bits_per_pixel_range(img, heif_channel.heif_channel_Y);
                if (fullBpp >= 8 && fullBpp <= 16)
                {
                    // Stage 2 uses standard BGRA when > 8192 so MipmapTileCache works, else respects useGpuYuv
                    bool stage2Gpu = useGpuYuv && srcWidth <= 8192 && srcHeight <= 8192;
                    fullSkImage = DecodeYuvPlanesToImage(img, 1, fullBpp, stage2Gpu, filePath, 0, metadata.SkiaColorSpace);
                }
            }

            if (fullSkImage is null)
            {
                heif_image_release(img);
                img = 0;
                err = heif_decode_image(
                    handle,
                    out img,
                    heif_colorspace.heif_colorspace_RGB,
                    heif_chroma.heif_chroma_interleaved_RGBA,
                    decOpts);
                if (err.code != 0 || img == 0)
                {
                    var msg = Marshal.PtrToStringUTF8(err.message) ?? "unknown";
                    throw new CodecDeclinedException($"libheif: heif_decode_image RGBA failed ({err.code}/{err.subcode}: {msg}) for {filePath}.");
                }
                fullSkImage = DecodeRgbaToBgraImage(img, hasAlpha, metadata.SkiaColorSpace);
            }

            sw.Stop();
            var prevBadge = HeifAccelOptions.GetTelemetry(filePath);
            var stage2Badge = string.IsNullOrEmpty(prevBadge)
                ? $"[{backendTag}+{renderTag} | Full {sw.ElapsedMilliseconds}ms]"
                : $"{prevBadge.TrimEnd(']')} ➔ Full +{sw.ElapsedMilliseconds}ms]";
            HeifAccelOptions.RecordTelemetry(filePath, stage2Badge);

            return new CodecDecodeResult
            {
                CodecId = "libheif",
                ContentKind = CodecContentKind.StaticRaster,
                SingleFrame = fullSkImage,
                Size = new Avalonia.Size(fullSkImage.Width, fullSkImage.Height),
                DecodeScale = 1.0,
                IsHdr = metadata.IsHdr,
                HasEmbeddedColorProfile = metadata.SkiaColorSpace is not null,
            };
        }
        catch (DllNotFoundException)
        {
            throw new CodecDeclinedException($"libheif.dll not found for {filePath}.");
        }
        finally
        {
            if (img != 0) heif_image_release(img);
            if (decOpts != 0) heif_decoding_options_free(decOpts);
            if (handle != 0) heif_image_handle_release(handle);
            if (ctx != 0) heif_context_free(ctx);
        }
    }


    private static unsafe SKImage? DecodeYuvPlanesToImage(
        nint img,
        int step,
        int bpp,
        bool useGpuYuv,
        string filePath,
        uint diskCacheTargetHeight,
        SKColorSpace? colorSpace)
    {
        var yWidth = heif_image_get_width(img, heif_channel.heif_channel_Y);
        var yHeight = heif_image_get_height(img, heif_channel.heif_channel_Y);
        var cbWidth = heif_image_get_width(img, heif_channel.heif_channel_Cb);
        var cbHeight = heif_image_get_height(img, heif_channel.heif_channel_Cb);

        if (yWidth <= 0 || yHeight <= 0 || cbWidth <= 0 || cbHeight <= 0)
            return null;

        var yPlane = heif_image_get_plane_readonly(img, heif_channel.heif_channel_Y, out var yStride);
        var cbPlane = heif_image_get_plane_readonly(img, heif_channel.heif_channel_Cb, out var cbStride);
        var crPlane = heif_image_get_plane_readonly(img, heif_channel.heif_channel_Cr, out var crStride);

        if (yPlane == null || cbPlane == null || crPlane == null)
            return null;

        int dstYWidth = yWidth / step;
        int dstYHeight = yHeight / step;
        int dstCbWidth = Math.Max(1, cbWidth / step);
        int dstCbHeight = Math.Max(1, cbHeight / step);

        if (dstYWidth <= 0 || dstYHeight <= 0)
            return null;

        int yBytes = checked(dstYWidth * dstYHeight);
        int cBytes = checked(dstCbWidth * dstCbHeight);

        byte* dstY = (byte*)NativeMemory.Alloc((nuint)yBytes);
        byte* dstCb = (byte*)NativeMemory.Alloc((nuint)cBytes);
        byte* dstCr = (byte*)NativeMemory.Alloc((nuint)cBytes);

        try
        {
            int shift = bpp - 8;
            bool is16Bit = bpp > 8;

            nint pSrcY = (nint)yPlane;
            nint pDstY = (nint)dstY;

            // Parallel extraction of 8-bit Luma (Y) plane
            Parallel.For(0, dstYHeight, dy =>
            {
                int sy = dy * step;
                byte* sRow = (byte*)pSrcY + ((long)sy * yStride);
                byte* dRow = (byte*)pDstY + ((long)dy * dstYWidth);

                if (is16Bit)
                {
                    ushort* s16 = (ushort*)sRow;
                    for (int dx = 0; dx < dstYWidth; dx++)
                    {
                        dRow[dx] = (byte)(s16[dx * step] >> shift);
                    }
                }
                else if (step == 1)
                {
                    Buffer.MemoryCopy(sRow, dRow, dstYWidth, dstYWidth);
                }
                else
                {
                    for (int dx = 0; dx < dstYWidth; dx++)
                    {
                        dRow[dx] = sRow[dx * step];
                    }
                }
            });

            nint pSrcCb = (nint)cbPlane;
            nint pSrcCr = (nint)crPlane;
            nint pDstCb = (nint)dstCb;
            nint pDstCr = (nint)dstCr;

            // Parallel extraction of 8-bit Chroma (Cb, Cr) planes
            Parallel.For(0, dstCbHeight, dcy =>
            {
                int scy = Math.Min(dcy * step, cbHeight - 1);
                byte* sCbRow = (byte*)pSrcCb + ((long)scy * cbStride);
                byte* sCrRow = (byte*)pSrcCr + ((long)scy * crStride);
                byte* dCbRow = (byte*)pDstCb + ((long)dcy * dstCbWidth);
                byte* dCrRow = (byte*)pDstCr + ((long)dcy * dstCbWidth);

                if (is16Bit)
                {
                    ushort* sCb16 = (ushort*)sCbRow;
                    ushort* sCr16 = (ushort*)sCrRow;
                    for (int dcx = 0; dcx < dstCbWidth; dcx++)
                    {
                        int scx = Math.Min(dcx * step, cbWidth - 1);
                        dCbRow[dcx] = (byte)(sCb16[scx] >> shift);
                        dCrRow[dcx] = (byte)(sCr16[scx] >> shift);
                    }
                }
                else if (step == 1)
                {
                    Buffer.MemoryCopy(sCbRow, dCbRow, dstCbWidth, dstCbWidth);
                    Buffer.MemoryCopy(sCrRow, dCrRow, dstCbWidth, dstCbWidth);
                }
                else
                {
                    for (int dcx = 0; dcx < dstCbWidth; dcx++)
                    {
                        int scx = Math.Min(dcx * step, cbWidth - 1);
                        dCbRow[dcx] = sCbRow[scx];
                        dCrRow[dcx] = sCrRow[scx];
                    }
                }
            });

            // Save Stage 1 planes asynchronously to NVMe disk cache if enabled
            if (diskCacheTargetHeight > 0)
            {
                HeifPreviewDiskCache.EnqueueSave(
                    filePath, diskCacheTargetHeight, step,
                    dstY, dstYWidth, dstYHeight,
                    dstCb, dstCr, dstCbWidth, dstCbHeight);
            }

            if (useGpuYuv)
            {
                // Zero-CPU RGB math: hand 3 planes directly to SkSL shader wrapper!
                var yuvImg = HeifYuvShader.WrapYuvPlanes(
                    dstY, dstYWidth, dstYHeight,
                    dstCb, dstCr, dstCbWidth, dstCbHeight,
                    colorSpace);
                dstY = null;
                dstCb = null;
                dstCr = null;
                return yuvImg;
            }
            else
            {
                var bgraImg = Convert8BitPlanesToBgra(
                    dstY, dstYWidth, dstYHeight,
                    dstCb, dstCr, dstCbWidth, dstCbHeight,
                    colorSpace);
                NativeMemory.Free(dstY); dstY = null;
                NativeMemory.Free(dstCb); dstCb = null;
                NativeMemory.Free(dstCr); dstCr = null;
                return bgraImg;
            }
        }
        catch
        {
            if (dstY != null) NativeMemory.Free(dstY);
            if (dstCb != null) NativeMemory.Free(dstCb);
            if (dstCr != null) NativeMemory.Free(dstCr);
            throw;
        }
    }


    internal static unsafe SKImage Convert8BitPlanesToBgra(
        byte* yPlane, int yWidth, int yHeight,
        byte* cbPlane, byte* crPlane, int cbWidth, int cbHeight,
        SKColorSpace? colorSpace)
    {
        var dstStride = yWidth * 4;
        var byteCount = checked(dstStride * yHeight);
        var bgraPtr = (byte*)NativeMemory.Alloc((nuint)byteCount);

        try
        {
            nint pY = (nint)yPlane;
            nint pCb = (nint)cbPlane;
            nint pCr = (nint)crPlane;
            nint pDst = (nint)bgraPtr;

            // Single-thread scalar loop when EnableGpuYuvShader is OFF so A/B comparison reflects CPU RGB conversion cost
            for (int dy = 0; dy < yHeight; dy++)
            {
                int cy = Math.Min((int)((long)dy * cbHeight / yHeight), cbHeight - 1);
                byte* yRow = (byte*)pY + ((long)dy * yWidth);
                byte* cbRow = (byte*)pCb + ((long)cy * cbWidth);
                byte* crRow = (byte*)pCr + ((long)cy * cbWidth);
                byte* dstRow = (byte*)pDst + ((long)dy * dstStride);

                for (int dx = 0; dx < yWidth; dx++)
                {
                    int cx = Math.Min((int)((long)dx * cbWidth / yWidth), cbWidth - 1);
                    int yVal = yRow[dx];
                    int cb = cbRow[cx] - 128;
                    int cr = crRow[cx] - 128;

                    int r = yVal + ((359 * cr) >> 8);
                    int g = yVal - ((88 * cb + 183 * cr) >> 8);
                    int b = yVal + ((454 * cb) >> 8);

                    int offset = dx * 4;
                    dstRow[offset] = (byte)Math.Clamp(b, 0, 255);
                    dstRow[offset + 1] = (byte)Math.Clamp(g, 0, 255);
                    dstRow[offset + 2] = (byte)Math.Clamp(r, 0, 255);
                    dstRow[offset + 3] = 255;
                }
            }

            return WrapNativeBgraAsImage(bgraPtr, yWidth, yHeight, dstStride, byteCount, false, colorSpace);
        }
        catch
        {
            NativeMemory.Free(bgraPtr);
            throw;
        }
    }


    private static unsafe SKImage DecodeRgbaToBgraImage(
        nint img,
        bool hasAlpha,
        SKColorSpace? colorSpace)
    {
        var width = heif_image_get_width(img, heif_channel.heif_channel_interleaved);
        var height = heif_image_get_height(img, heif_channel.heif_channel_interleaved);
        var srcPtr = heif_image_get_plane_readonly(img, heif_channel.heif_channel_interleaved, out var srcStride);

        if (width <= 0 || height <= 0 || srcPtr == null)
            throw new InvalidDataException("libheif returned an invalid RGBA image plane.");

        var dstStride = width * 4;
        var byteCount = checked(dstStride * height);
        var bgraPtr = (byte*)NativeMemory.Alloc((nuint)byteCount);

        try
        {
            for (int y = 0; y < height; y++)
            {
                byte* srcRow = srcPtr + (y * srcStride);
                byte* dstRow = bgraPtr + (y * dstStride);

                for (int x = 0; x < width; x++)
                {
                    int off = x * 4;
                    dstRow[off] = srcRow[off + 2];
                    dstRow[off + 1] = srcRow[off + 1];
                    dstRow[off + 2] = srcRow[off];
                    dstRow[off + 3] = srcRow[off + 3];
                }
            }

            return WrapNativeBgraAsImage(bgraPtr, width, height, dstStride, byteCount, hasAlpha, colorSpace);
        }
        catch
        {
            NativeMemory.Free(bgraPtr);
            throw;
        }
    }


    private static unsafe SKImage WrapNativeBgraAsImage(
        byte* bgraPtr,
        int width,
        int height,
        int stride,
        int byteCount,
        bool hasAlpha,
        SKColorSpace? colorSpace)
    {
        var alphaType = hasAlpha ? SKAlphaType.Unpremul : SKAlphaType.Opaque;
        var info = new SKImageInfo(width, height, SKColorType.Bgra8888, alphaType);
        if (colorSpace is not null)
        {
            info = info.WithColorSpace(colorSpace);
        }

        var state = new NativeBufferReleaseState(byteCount);
        GC.AddMemoryPressure(byteCount);

        SKData? data = null;
        try
        {
            data = SKData.Create((nint)bgraPtr, byteCount, ReleaseNativeBuffer, state);
            var image = SKImage.FromPixels(info, data, stride);
            if (image is null)
            {
                throw new InvalidDataException("SKImage.FromPixels returned null.");
            }
            data.Dispose();
            return image;
        }
        catch
        {
            if (data is not null) data.Dispose();
            else NativeMemory.Free(bgraPtr);
            state.ReleasePressure();
            throw;
        }
    }


    private static unsafe void ReleaseNativeBuffer(nint address, object? context)
    {
        if (address != 0)
        {
            NativeMemory.Free((void*)address);
        }
        if (context is NativeBufferReleaseState state)
        {
            state.ReleasePressure();
        }
    }


    private sealed class NativeBufferReleaseState(long byteCount)
    {
        private long _byteCount = byteCount;

        public void ReleasePressure()
        {
            var bytes = Interlocked.Exchange(ref _byteCount, 0);
            if (bytes > 0)
            {
                GC.RemoveMemoryPressure(bytes);
            }
        }
    }
}
