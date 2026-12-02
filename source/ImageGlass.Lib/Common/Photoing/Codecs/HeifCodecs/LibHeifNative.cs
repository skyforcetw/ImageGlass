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
using System;
using System.Runtime.InteropServices;

namespace ImageGlass.Common.Photoing;

internal static unsafe partial class LibHeifNative
{
    private const string LibName = "libheif";

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetDllDirectory(string lpPathName);

    static LibHeifNative()
    {
        SetDllDirectory(AppContext.BaseDirectory);
        NativeLibrary.SetDllImportResolver(typeof(LibHeifNative).Assembly, static (libraryName, assembly, searchPath) =>
        {
            if (libraryName == LibName)
            {
                var fullPath = System.IO.Path.Combine(AppContext.BaseDirectory, "libheif.dll");
                if (NativeLibrary.TryLoad(fullPath, out var handle))
                {
                    return handle;
                }
            }
            return 0;
        });
    }

    internal enum heif_colorspace : int
    {
        heif_colorspace_undefined = 99,
        heif_colorspace_YCbCr = 1,
        heif_colorspace_RGB = 2,
        heif_colorspace_monochrome = 3,
    }

    internal enum heif_chroma : int
    {
        heif_chroma_undefined = 99,
        heif_chroma_monochrome = 0,
        heif_chroma_420 = 1,
        heif_chroma_422 = 2,
        heif_chroma_444 = 3,
        heif_chroma_interleaved_RGB = 10,
        heif_chroma_interleaved_RGBA = 11,
        heif_chroma_interleaved_RRGGBB_BE = 12,
        heif_chroma_interleaved_RRGGBBAA_BE = 13,
        heif_chroma_interleaved_RRGGBB_LE = 14,
        heif_chroma_interleaved_RRGGBBAA_LE = 15,
    }

    internal enum heif_channel : int
    {
        heif_channel_Y = 0,
        heif_channel_Cb = 1,
        heif_channel_Cr = 2,
        heif_channel_R = 3,
        heif_channel_G = 4,
        heif_channel_B = 5,
        heif_channel_Alpha = 6,
        heif_channel_interleaved = 10,
    }

    internal enum heif_color_profile_type : uint
    {
        heif_color_profile_type_not_present = 0,
        heif_color_profile_type_nclx = 0x6E636C78, // 'nclx'
        heif_color_profile_type_rICC = 0x72494343, // 'rICC'
        heif_color_profile_type_prof = 0x70726F66, // 'prof'
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct heif_error
    {
        public int code;
        public int subcode;
        public nint message;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct heif_color_profile_nclx
    {
        public byte version;
        public ushort color_primaries;
        public ushort transfer_characteristics;
        public ushort matrix_coefficients;
        public byte full_range_flag;
        public float color_primary_red_x, color_primary_red_y;
        public float color_primary_green_x, color_primary_green_y;
        public float color_primary_blue_x, color_primary_blue_y;
        public float color_primary_white_x, color_primary_white_y;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct heif_decoding_options_prefix
    {
        public byte version;
        public byte ignore_transformations;
        public nint start_progress;
        public nint on_progress;
        public nint end_progress;
        public nint progress_user_data;
        public byte convert_hdr_to_8bit;
        public byte strict_decoding;
        public nint decoder_id;
    }

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern nint heif_decoding_options_alloc();

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void heif_decoding_options_free(nint options);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern heif_error heif_init(nint parameters);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern nint heif_context_alloc();

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void heif_context_free(nint ctx);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void heif_context_set_max_decoding_threads(nint ctx, int max_threads);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern heif_error heif_context_read_from_file(
        nint ctx,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string filename,
        nint options);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern heif_error heif_context_get_primary_image_handle(
        nint ctx,
        out nint handle);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void heif_image_handle_release(nint handle);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int heif_image_handle_get_width(nint handle);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int heif_image_handle_get_height(nint handle);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int heif_image_handle_has_alpha_channel(nint handle);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern heif_color_profile_type heif_image_handle_get_color_profile_type(nint handle);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern nuint heif_image_handle_get_raw_color_profile_size(nint handle);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern heif_error heif_image_handle_get_raw_color_profile(nint handle, byte* out_data);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern heif_error heif_image_handle_get_nclx_color_profile(nint handle, out nint out_nclx);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void heif_nclx_color_profile_free(nint nclx);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int heif_image_handle_get_number_of_metadata_blocks(
        nint handle,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string? type_filter);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int heif_image_handle_get_list_of_metadata_block_IDs(
        nint handle,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string? type_filter,
        uint* ids,
        int count);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern nuint heif_image_handle_get_metadata_block_size(nint handle, uint metadata_id);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern heif_error heif_image_handle_get_metadata_block(
        nint handle,
        uint metadata_id,
        byte* out_data);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern heif_error heif_decode_image(
        nint handle,
        out nint out_img,
        heif_colorspace colorspace,
        heif_chroma chroma,
        nint options);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void heif_image_release(nint img);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int heif_image_get_width(nint img, heif_channel channel);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int heif_image_get_height(nint img, heif_channel channel);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern byte* heif_image_get_plane_readonly(nint img, heif_channel channel, out int out_stride);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int heif_image_get_bits_per_pixel_range(nint img, heif_channel channel);
}
