<div align="center">

# ⚡ ImageGlass — High-Speed HEIF / HIF Edition

### Near-Instant `.hif` / `.heic` / `.heif` Viewing on Top of ImageGlass 10
### 基於 ImageGlass 10 的 `.hif` / `.heic` / `.heif` 秒開加速版

An experimental community fork of [**ImageGlass**](https://github.com/d2phap/ImageGlass) focused on solving high-resolution **HEIF / HEIC / Sony & Canon 10-bit HIF** browsing latency — bringing near-instant photo switching through native `libheif` decoding, GPU SkSL YUV rendering, NVMe preview caching, and 2-stage progressive loading.

本專案基於開源看圖軟體 [**ImageGlass 10**](https://github.com/d2phap/ImageGlass) 進行改良，專注解決高畫素相機 **`.hif` / `.heic` / `.heif`** 圖片切圖緩慢的痛點，透過原生 `libheif` 解碼、GPU SkSL YUV 著色器、NVMe 預覽磁碟快取與兩階段漸進載入，達到**近乎秒開圖**的瀏覽體驗。

> 🙏 **Built on Open Source / 感謝開源社群**：Huge thanks to [**Duong Dieu Phap (d2phap)**](https://github.com/d2phap) and all contributors of [**ImageGlass**](https://github.com/d2phap/ImageGlass) for creating such a fast, modern, open-source (GPLv3) photo viewer. This fork builds directly upon ImageGlass 10's architecture and aims to contribute high-performance HEIF/HIF acceleration back to the community.

<br/>

[**⬇️ Download Latest Release**](https://github.com/skyforcetw/ImageGlass/releases) &nbsp;•&nbsp;
[**🏠 Official ImageGlass**](https://github.com/d2phap/ImageGlass) &nbsp;•&nbsp;
[**💖 Support Official Author**](https://imageglass.org/donate)

</div>

---

## 🚀 Key Highlights / 核心加速特點

### English

High-resolution `.hif` / `.heic` photos (e.g., 24MP–61MP camera HIF files) traditionally suffer from noticeable lag when browsing rapidly due to single-threaded decoding, heavy CPU YUV-to-RGB color conversion, and full-frame blocking before display. This fork introduces a dedicated **Native HEIF Acceleration Pipeline**:

| Optimization | What It Does |
| :--- | :--- |
| **1. Native `libheif` + FFmpeg AVX2** | Direct P/Invoke integration with `libheif`, supporting runtime switching between **FFmpeg AVX2 multi-threaded HEVC**, **libde265**, and legacy **Magick.NET** fallback. |
| **2. Zero-CPU-Conversion GPU YUV Shader** | Uses Skia **SkSL (`SKRuntimeEffect`)** to upload YCbCr planes directly to the GPU and perform color conversion on the fly in `PhotoRenderer`, eliminating CPU RGB conversion bottlenecks. |
| **3. NVMe Stage 1 Preview Disk Cache** | Stores downsampled 8-bit YCbCr preview planes locally using `NativeMemory` + `RandomAccess.Read` (zero managed LOH allocations, automatic 4 GB LRU pruning) for near-instant repeat browsing. |
| **4. 2-Stage Progressive Loading** | Displays the Stage 1 preview immediately, then seamlessly swaps in the Stage 2 full-resolution frame in-place (`UpgradeImageInPlace`) **without resetting zoom or pan state**, plus RAM frame recycling. |
| **5. Built-in A/B Benchmark & On-Demand EXIF** | Right-click menu to toggle backends, NVMe cache, GPU YUV shader, live title-bar decode timing (`ms`), and zero-overhead on-demand EXIF inspection (localized in English, 繁體中文, and 简体中文). |

### 繁體中文

高畫素相機的 `.hif` / `.heic` 照片（如 24MP–61MP）在傳統看圖流程中，常因單執行緒解碼、龐大的 CPU YUV 轉 RGB 運算與等待整張原圖解完才顯示，造成切圖明顯卡頓。本分支導入了專用的 **原生 HEIF 加速管線**：

| 最佳化項目 | 解決的問題與效果 |
| :--- | :--- |
| **1. 原生 `libheif` + FFmpeg AVX2** | 直接透過 P/Invoke 整合 `libheif`，支援於執行期即時切換 **FFmpeg AVX2 多執行緒 HEVC**、**libde265** 與原版 **Magick.NET** 後端。 |
| **2. SkSL GPU YUV Shader（零 CPU 轉換）** | 透過 Skia **SkSL (`SKRuntimeEffect`)** 將 YCbCr 平面直接送交 GPU 於 `PhotoRenderer` 即時轉換顯示，徹底消除 CPU 色彩轉換瓶頸。 |
| **3. NVMe Stage 1 預覽磁碟快取** | 以 `NativeMemory` 搭配 `RandomAccess.Read`（零託管 LOH 記憶體配置、內建 4 GB 自動 LRU 清理）儲存 8-bit YCbCr 預覽快取，重複瀏覽近乎秒開。 |
| **4. 兩階段漸進載入** | 先瞬間顯示 Stage 1 預覽圖，背景解完 Stage 2 原圖後原地無縫替換（`UpgradeImageInPlace`）且**不重置縮放與拖曳位置**，並回收 RAM 影像快取。 |
| **5. 內建 A/B 效能對照與按需讀取 EXIF** | 右鍵選單可即時開關解碼後端、NVMe 快取、GPU YUV Shader、標題列即時耗時（`ms`）與零負擔按需讀取 EXIF（內建英文、繁體中文、簡體中文語系）。 |

---

## 📦 Quick Start / 快速上手 (Windows x64 Portable)

### English
1. Download the latest `ImageGlass-*-win-x64.zip` from [**Releases**](https://github.com/skyforcetw/ImageGlass/releases).
2. Extract and run `ImageGlass.exe` (compiled with **.NET NativeAOT** — no .NET runtime installation required).
3. Open any `.hif` / `.heic` / `.heif` photo and **right-click → ⚡ HEIF acceleration** to toggle options or compare performance against legacy Magick.NET.

### 繁體中文
1. 前往 [**Releases**](https://github.com/skyforcetw/ImageGlass/releases) 下載最新版的 `ImageGlass-*-win-x64.zip`。
2. 解壓縮後直接執行 `ImageGlass.exe`（採 **.NET NativeAOT** 編譯，免安裝 .NET Runtime）。
3. 開啟任意 `.hif` / `.heic` / `.heif` 圖片，按 **右鍵 → ⚡ HEIF 加速比較** 即可即時切換各項加速選項，或與原版 Magick.NET 進行速度對照。

### System Requirements / 系統需求
- Windows 10 (1809 / build 17763) or Windows 11 (x64)
- Microsoft Visual C++ Redistributable (x64)

---

## 🖼️ Upstream ImageGlass Features

Everything from official **ImageGlass 10** remains intact:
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
