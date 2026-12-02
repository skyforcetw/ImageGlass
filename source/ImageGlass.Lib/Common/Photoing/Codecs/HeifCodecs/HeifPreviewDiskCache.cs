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
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace ImageGlass.Common.Photoing;

/// <summary>
/// Ultra-fast NVMe disk cache for Stage 1 HEIC / HEIF / HIF 8-bit YCbCr planes.
/// Reads directly into unmanaged <see cref="NativeMemory"/> via <see cref="RandomAccess.Read"/>
/// with zero managed LOH allocations and automatic 4 GB LRU pruning.
/// </summary>
public static class HeifPreviewDiskCache
{
    private const uint Magic = 0x50464948; // 'HIFP'
    private const int HeaderSize = 24;
    private const long MaxCacheBytes = 4L * 1024 * 1024 * 1024; // 4 GB LRU cap

    private static readonly string _cacheDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ImageGlass", "_cache", "heif_previews");

    private static readonly Channel<WriteJob> _writeChannel = Channel.CreateBounded<WriteJob>(
        new BoundedChannelOptions(12)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = false,
        });

    private static int _writesSincePrune;

    static HeifPreviewDiskCache()
    {
        try
        {
            Directory.CreateDirectory(_cacheDir);
        }
        catch { }

        _ = Task.Factory.StartNew(
            ProcessWriteQueueAsync,
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default);
    }


    private sealed record WriteJob(
        string CachePath,
        int YWidth, int YHeight,
        int CbWidth, int CbHeight,
        int Step,
        byte[] Payload);


    private static string? GetCacheFilePath(string sourceFilePath, uint targetHeight)
    {
        try
        {
            var fi = new FileInfo(sourceFilePath);
            if (!fi.Exists) return null;

            var key = $"{fi.FullName}|{fi.LastWriteTimeUtc.Ticks}|{fi.Length}|h={targetHeight}";
            Span<byte> hash = stackalloc byte[32];
            SHA256.HashData(Encoding.UTF8.GetBytes(key), hash);
            var hex = Convert.ToHexString(hash[..16]);
            return Path.Combine(_cacheDir, $"{hex}.hifp");
        }
        catch
        {
            return null;
        }
    }


    /// <summary>
    /// Attempts to load a cached Stage 1 preview directly into an <see cref="SKImage"/> (either SkSL YUV or BGRA).
    /// </summary>
    public static unsafe bool TryLoad(
        string sourceFilePath,
        uint targetHeight,
        SKColorSpace? colorSpace,
        out SKImage? image,
        out int step)
    {
        image = null;
        step = 1;

        if (!HeifAccelOptions.EnableDiskCache || targetHeight == 0)
            return false;

        var cachePath = GetCacheFilePath(sourceFilePath, targetHeight);
        if (cachePath is null || !File.Exists(cachePath))
            return false;

        byte* yPtr = null;
        byte* cbPtr = null;
        byte* crPtr = null;

        try
        {
            using var handle = File.OpenHandle(cachePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, FileOptions.SequentialScan);
            var fileLen = RandomAccess.GetLength(handle);
            if (fileLen <= HeaderSize) return false;

            Span<byte> header = stackalloc byte[HeaderSize];
            if (RandomAccess.Read(handle, header, 0) != HeaderSize) return false;

            if (BinaryPrimitives.ReadUInt32LittleEndian(header[0..4]) != Magic) return false;
            int yW = BinaryPrimitives.ReadInt32LittleEndian(header[4..8]);
            int yH = BinaryPrimitives.ReadInt32LittleEndian(header[8..12]);
            int cbW = BinaryPrimitives.ReadInt32LittleEndian(header[12..16]);
            int cbH = BinaryPrimitives.ReadInt32LittleEndian(header[16..20]);
            step = BinaryPrimitives.ReadInt32LittleEndian(header[20..24]);

            if (yW <= 0 || yH <= 0 || cbW <= 0 || cbH <= 0 || step < 1) return false;

            int yBytes = checked(yW * yH);
            int cBytes = checked(cbW * cbH);
            if (fileLen != HeaderSize + (long)yBytes + cBytes + cBytes) return false;

            yPtr = (byte*)NativeMemory.Alloc((nuint)yBytes);
            cbPtr = (byte*)NativeMemory.Alloc((nuint)cBytes);
            crPtr = (byte*)NativeMemory.Alloc((nuint)cBytes);

            long off = HeaderSize;
            if (RandomAccess.Read(handle, new Span<byte>(yPtr, yBytes), off) != yBytes)
                throw new EndOfStreamException();
            off += yBytes;

            if (RandomAccess.Read(handle, new Span<byte>(cbPtr, cBytes), off) != cBytes)
                throw new EndOfStreamException();
            off += cBytes;

            if (RandomAccess.Read(handle, new Span<byte>(crPtr, cBytes), off) != cBytes)
                throw new EndOfStreamException();

            if (HeifAccelOptions.EnableGpuYuvShader && HeifYuvShader.IsSupported)
            {
                // Ownership of yPtr, cbPtr, crPtr transfers directly to WrapYuvPlanes (zero CPU RGB math!)
                image = HeifYuvShader.WrapYuvPlanes(yPtr, yW, yH, cbPtr, crPtr, cbW, cbH, colorSpace);
                yPtr = null;
                cbPtr = null;
                crPtr = null;
                return true;
            }
            else
            {
                // CPU YUV -> BGRA conversion when GPU shader toggle is OFF
                image = HeifCodec.Convert8BitPlanesToBgra(yPtr, yW, yH, cbPtr, crPtr, cbW, cbH, colorSpace);
                NativeMemory.Free(yPtr); yPtr = null;
                NativeMemory.Free(cbPtr); cbPtr = null;
                NativeMemory.Free(crPtr); crPtr = null;
                return image is not null;
            }
        }
        catch
        {
            if (yPtr != null) NativeMemory.Free(yPtr);
            if (cbPtr != null) NativeMemory.Free(cbPtr);
            if (crPtr != null) NativeMemory.Free(crPtr);
            return false;
        }
    }


    /// <summary>
    /// Queues an asynchronous background write of 8-bit Y, Cb, Cr planes to the NVMe disk cache.
    /// </summary>
    public static unsafe void EnqueueSave(
        string sourceFilePath,
        uint targetHeight,
        int step,
        byte* yPtr, int yWidth, int yHeight,
        byte* cbPtr, byte* crPtr, int cbWidth, int cbHeight)
    {
        if (!HeifAccelOptions.EnableDiskCache || targetHeight == 0)
            return;

        var cachePath = GetCacheFilePath(sourceFilePath, targetHeight);
        if (cachePath is null || File.Exists(cachePath))
            return;

        try
        {
            int yBytes = checked(yWidth * yHeight);
            int cBytes = checked(cbWidth * cbHeight);
            var payload = new byte[HeaderSize + yBytes + cBytes + cBytes];

            var span = payload.AsSpan();
            BinaryPrimitives.WriteUInt32LittleEndian(span[0..4], Magic);
            BinaryPrimitives.WriteInt32LittleEndian(span[4..8], yWidth);
            BinaryPrimitives.WriteInt32LittleEndian(span[8..12], yHeight);
            BinaryPrimitives.WriteInt32LittleEndian(span[12..16], cbWidth);
            BinaryPrimitives.WriteInt32LittleEndian(span[16..20], cbHeight);
            BinaryPrimitives.WriteInt32LittleEndian(span[20..24], step);

            new ReadOnlySpan<byte>(yPtr, yBytes).CopyTo(span.Slice(HeaderSize, yBytes));
            new ReadOnlySpan<byte>(cbPtr, cBytes).CopyTo(span.Slice(HeaderSize + yBytes, cBytes));
            new ReadOnlySpan<byte>(crPtr, cBytes).CopyTo(span.Slice(HeaderSize + yBytes + cBytes, cBytes));

            _writeChannel.Writer.TryWrite(new WriteJob(cachePath, yWidth, yHeight, cbWidth, cbHeight, step, payload));
        }
        catch { }
    }


    private static async Task ProcessWriteQueueAsync()
    {
        await foreach (var job in _writeChannel.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            try
            {
                if (File.Exists(job.CachePath)) continue;

                Directory.CreateDirectory(_cacheDir);
                var tmpPath = $"{job.CachePath}.{Environment.ProcessId}.{ Guid.NewGuid():N}.tmp";
                await File.WriteAllBytesAsync(tmpPath, job.Payload).ConfigureAwait(false);
                File.Move(tmpPath, job.CachePath, overwrite: true);

                if (Interlocked.Increment(ref _writesSincePrune) >= 20)
                {
                    Interlocked.Exchange(ref _writesSincePrune, 0);
                    PruneIfOverBudget();
                }
            }
            catch { }
        }
    }


    private static void PruneIfOverBudget()
    {
        try
        {
            var dir = new DirectoryInfo(_cacheDir);
            if (!dir.Exists) return;

            var files = dir.GetFiles("*.hifp");
            long total = files.Sum(f => f.Length);
            if (total <= MaxCacheBytes) return;

            foreach (var f in files.OrderBy(f => f.LastAccessTimeUtc))
            {
                try
                {
                    var len = f.Length;
                    f.Delete();
                    total -= len;
                    if (total <= (long)(MaxCacheBytes * 0.8)) break;
                }
                catch { }
            }
        }
        catch { }
    }


    /// <summary>
    /// Gets the total size in bytes currently used by the NVMe preview cache.
    /// </summary>
    public static long GetTotalCacheBytes()
    {
        try
        {
            var dir = new DirectoryInfo(_cacheDir);
            if (!dir.Exists) return 0;
            return dir.EnumerateFiles("*.hifp").Sum(f => f.Length);
        }
        catch
        {
            return 0;
        }
    }


    /// <summary>
    /// Deletes all cached Stage 1 preview files on disk.
    /// </summary>
    public static void ClearAll()
    {
        try
        {
            var dir = new DirectoryInfo(_cacheDir);
            if (!dir.Exists) return;
            foreach (var f in dir.EnumerateFiles("*"))
            {
                try { f.Delete(); } catch { }
            }
        }
        catch { }
    }
}
