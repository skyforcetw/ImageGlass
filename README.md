<div align="center">

# ⚡ ImageGlass — High-Speed HEIF / HIF Edition

### Near-Instant `.hif` / `.heic` / `.heif` Viewing on Top of ImageGlass 10

An experimental community fork of [**ImageGlass**](https://github.com/d2phap/ImageGlass) focused on solving high-resolution **HEIF / HEIC / Sony & Canon 10-bit HIF** browsing latency — bringing near-instant photo switching through native `libheif` decoding, GPU SkSL YUV rendering, NVMe preview caching, and 2-stage progressive loading.

> 🙏 **Built on Open Source**: Huge thanks to [**Duong Dieu Phap (d2phap)**](https://github.com/d2phap) and all contributors of [**ImageGlass**](https://github.com/d2phap/ImageGlass) for creating such a fast, modern, open-source (GPLv3) cross-platform photo viewer. This fork builds directly upon ImageGlass 10's architecture and exists to explore and contribute high-performance HEIF/HIF acceleration back to the community.

<br/>

[**⬇️ Download Latest Release**](https://github.com/skyforcetw/ImageGlass/releases) &nbsp;•&nbsp;
[**🏠 Official ImageGlass**](https://github.com/d2phap/ImageGlass) &nbsp;•&nbsp;
[**💖 Support Official Author**](https://imageglass.org/donate)

</div>

---

## 🚀 Why This Fork? (Solving the HEIF / HIF Bottleneck)

High-resolution `.hif` / `.heic` photos (e.g., 24MP–61MP camera HIF files) traditionally suffer from noticeable lag when browsing rapidly, due to single-threaded decoding, heavy CPU YUV-to-RGB color conversion, and full-frame blocking before display.

This fork introduces a dedicated **Native HEIF Acceleration Pipeline** designed for **near-instant browsing**:

| Optimization | What It Does |
| :--- | :--- |
| **1. Native `libheif` + FFmpeg AVX2** | Direct P/Invoke integration with `libheif`, supporting runtime switching between **FFmpeg AVX2 multi-threaded HEVC**, **libde265**, and legacy **Magick.NET** fallback. |
| **2. Zero-CPU-Conversion GPU YUV Shader** | Uses Skia **SkSL (`SKRuntimeEffect`)** to upload YCbCr planes directly to the GPU and perform color conversion on the fly in `PhotoRenderer`, eliminating CPU RGB conversion bottlenecks. |
| **3. NVMe Stage 1 Preview Disk Cache** | Stores downsampled 8-bit YCbCr preview planes locally using `NativeMemory` + `RandomAccess.Read` (zero managed LOH allocations, automatic 4 GB LRU pruning) for near-instant repeat browsing. |
| **4. 2-Stage Progressive Loading** | Displays the Stage 1 preview immediately, then seamlessly swaps in the Stage 2 full-resolution frame in-place (`UpgradeImageInPlace`) **without resetting zoom or pan state**, plus RAM frame recycling. |
| **5. Built-in A/B Benchmark & On-Demand EXIF** | Right-click menu to toggle backends, NVMe cache, GPU YUV shader, live title-bar decode timing (`ms`), and zero-overhead on-demand EXIF inspection (localized in English, 繁體中文, and 简体中文). |

---

## 🇹🇼 繁體中文簡介

本專案基於開源看圖軟體 [**ImageGlass 10**](https://github.com/d2phap/ImageGlass) 進行改良，專注解決高畫素相機 **`.hif` / `.heic` / `.heif`** 圖片切圖緩慢的痛點，透過以下四層架構達到**近乎秒開圖**的瀏覽體驗：

1. **原生 `libheif` + FFmpeg AVX2 多執行緒解碼**：大幅縮短 HEVC 解碼時間，並支援即時切換 `FFmpeg` / `libde265` / `Magick.NET` 進行效能對照。
2. **SkSL GPU YUV Shader（零 CPU 色彩轉換）**：直接將 YCbCr 平面交由 GPU 著色器轉換顯示，省去龐大的 CPU RGB 轉換耗時。
3. **NVMe 本機預覽磁碟快取**：採用 `NativeMemory` 與 `RandomAccess.Read` 零託管堆積配置，內建 4 GB 自動 LRU 清理。
4. **兩階段漸進載入**：先瞬間顯示 Stage 1 預覽圖，背景解完 Stage 2 原圖後原地無縫替換（不重置縮放與拖曳位置），並於標題列即時顯示解碼耗時（ms）。

---

## 📦 Quick Start (Windows x64 Portable)

1. Download the latest `ImageGlass-*-win-x64.zip` from [**Releases**](https://github.com/skyforcetw/ImageGlass/releases).
2. Extract and run `ImageGlass.exe` (compiled with **.NET NativeAOT** — no .NET runtime installation required).
3. Open any `.hif` / `.heic` / `.heif` photo and **right-click → ⚡ HEIF Acceleration** to toggle acceleration options or compare performance against the legacy Magick.NET pipeline.

### System Requirements
- Windows 10 (1809 / build 17763) or Windows 11 (x64)
- Microsoft Visual C++ Redistributable (x64)

---

## 🖼️ Upstream ImageGlass Features

Everything you love from official **ImageGlass 10** remains intact:
- Supports 90+ image formats (`WEBP`, `JXL`, `SVG`, `HEIC`, `AVIF`, `HDR`, RAW, etc.)
- Hardware-aware smart caching & Turbo browsing mode
- Color management and HDR tone mapping
- Frameless, Window Fit, and Fullscreen modes
- Built-in tools: Crop, Resize, Color Picker, Frame Navigation, Projector, and more
- Themes, custom layouts, hotkeys, and plugin support via [ImageGlass.SDK](https://github.com/ImageGlass/SDK)

---

## 🙏 Acknowledgments & License

- **Upstream Project**: [d2phap/ImageGlass](https://github.com/d2phap/ImageGlass) by [Duong Dieu Phap](https://github.com/d2phap)
- **License**: GNU General Public License v3.0 ([LICENSE](LICENSE))
- If you enjoy ImageGlass, please consider supporting the official author at [**imageglass.org/donate**](https://imageglass.org/donate) or purchasing **ImageGlass Pro** at [**imageglass.org/pricing**](https://imageglass.org/pricing).
