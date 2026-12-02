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
using Avalonia.Threading;
using System;
using System.Collections.Concurrent;

namespace ImageGlass.Common.Photoing;

/// <summary>
/// Decoder backend selection for HEIC / HEIF / HIF A/B comparison.
/// </summary>
public enum HeifDecoderBackend
{
    /// <summary>FFmpeg libavcodec AVX2 multi-threaded HEVC decoder inside libheif.</summary>
    FFmpeg = 0,

    /// <summary>Standard libde265 decoder inside libheif.</summary>
    LibDe265 = 1,

    /// <summary>Legacy Magick.NET fallback pipeline (baseline comparison).</summary>
    MagickFallback = 2,
}


/// <summary>
/// Runtime switches and live per-photo timing telemetry for HEIF acceleration comparison.
/// </summary>
public static class HeifAccelOptions
{
    private static readonly ConcurrentDictionary<string, string> _telemetryByFile =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>1. Selected HEVC decoder backend (default: FFmpeg AVX2).</summary>
    public static HeifDecoderBackend Backend { get; set; } = HeifDecoderBackend.FFmpeg;

    /// <summary>2. Enable NVMe local Stage 1 preview disk cache.</summary>
    public static bool EnableDiskCache { get; set; } = true;

    /// <summary>3. Enable GPU SkSL YUV->RGB shader + parallel SIMD plane extraction.</summary>
    public static bool EnableGpuYuvShader { get; set; } = true;

    /// <summary>Show live decode path and elapsed milliseconds in the window title bar.</summary>
    public static bool ShowTitleBarTelemetry { get; set; } = true;

    /// <summary>Fired on the UI thread whenever telemetry or acceleration mode changes.</summary>
    public static event Action? TelemetryChanged;


    /// <summary>
    /// Records a telemetry badge (e.g. <c>[FFmpeg+SkSL | DiskHit 4ms]</c>) for a file path.
    /// </summary>
    public static void RecordTelemetry(string? filePath, string badge)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return;

        _telemetryByFile[filePath] = badge;
        NotifyChanged();
    }

    /// <summary>
    /// Marks that the full-resolution Stage 2 texture has been swapped onto the screen in-place.
    /// </summary>


    /// <summary>
    /// Updates the title bar badge with the exact <see cref="SKImage"/> dimensions currently rendered on screen.
    /// </summary>
    public static void SetRenderedSize(string? filePath, int width, int height)
    {
        if (string.IsNullOrWhiteSpace(filePath) || width <= 0 || height <= 0) return;

        var sizeTag = $"{width}x{height}";
        if (_telemetryByFile.TryGetValue(filePath, out var existing))
        {
            var idx = existing.IndexOf(" | tex=", StringComparison.Ordinal);
            var basePart = idx >= 0 ? existing[..idx] : existing.TrimEnd(']');
            _telemetryByFile[filePath] = $"{basePart} | tex={sizeTag}]";
        }
        else
        {
            _telemetryByFile[filePath] = $"[tex={sizeTag}]";
        }
        NotifyChanged();
    }

    /// <summary>
    /// Marks that the full-resolution Stage 2 texture has been swapped onto the screen in-place.
    /// </summary>
    public static void MarkUpgradedInPlace(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return;

        if (_telemetryByFile.TryGetValue(filePath, out var existing) && !existing.Contains('✓'))
        {
            _telemetryByFile[filePath] = existing.TrimEnd(']') + " ✓]";
            NotifyChanged();
        }
    }


    /// <summary>
    /// Gets the latest telemetry badge for <paramref name="filePath"/>, or empty string if none.
    /// </summary>
    public static string GetTelemetry(string? filePath)
    {
        if (!ShowTitleBarTelemetry || string.IsNullOrWhiteSpace(filePath)) return string.Empty;
        return _telemetryByFile.TryGetValue(filePath, out var badge) ? badge : string.Empty;
    }


    /// <summary>
    /// Clears recorded per-file telemetry badges (called when switching modes and flushing RAM cache).
    /// </summary>
    public static void ClearTelemetry()
    {
        _telemetryByFile.Clear();
        NotifyChanged();
    }

    /// <summary>
    /// Marks that the full-resolution Stage 2 texture has been swapped onto the screen in-place.
    /// </summary>


    /// <summary>
    /// Notifies listeners (e.g. MainWindow title bar) on the UI thread.
    /// </summary>
    public static void NotifyChanged()
    {
        if (TelemetryChanged is not { } handler) return;

        if (Dispatcher.UIThread.CheckAccess())
        {
            handler();
        }
        else
        {
            Dispatcher.UIThread.Post(handler, DispatcherPriority.Background);
        }
    }
}
