# wushiZIP 1.7.1

[简体中文](README.md)

The current organized version is **1.7.1**, tagged [v1.7.1](https://github.com/Kinotern/wushiZIP/tree/v1.7.1). It builds on the author’s 1.7.0 source with the repository structure, release entry points, and cloud builds organized.

wushiZIP runs on Windows, Linux and Android. The iOS and macOS (Mac Catalyst) ports share the 7-Zip ZS engine, 54 checksum algorithms, SSE v3/v4 with ten ciphers, and ZIP-based media containers. See the [platform comparison](Apple/平台对照.md) and [Apple build notes](Apple/README.md) for limitations.

## File search and Linux

Enable **Regular expression** (正则表达式) to treat the full query, including spaces, as one pattern. Try `\.(zip|7z|rar)$` for archives or `\.\d{3}$` for numbered volumes. Patterns are case insensitive by default and limited to 1,024 characters. Android uses Java Pattern; the other platforms use .NET Regex. On iOS and macOS, you can also search within the current archive folder and its descendants, select all matches and export them. Selections persist across searches.

Press **Ctrl+F** in the Windows extraction, compression or checksum window. On Linux, choose Find files. Select a folder on Android, iOS or macOS using the system picker. Combine terms with spaces, e.g. `lecture *.zip`. Wildcards match the whole name; simple terms match substrings. Toggle subfolders, archive filtering, path and case sensitivity. Search reads metadata only. Refresh the in-memory index to pick up changes. Narrow your query beyond 2,000 displayed results on Windows/Linux or 500 on Apple/Android.

**wushiZIP-linux-amd64** contains a self-contained Ubuntu 24.04 x86-64 desktop package for search, archive listing, compression, split volumes, extraction and checksums. Install with `sudo apt install ./wushizip_*_amd64.deb` and launch `wushizip`. Build with .NET 11, Python 3, GCC/G++ and dpkg via `bash Linux/package.sh`.

## GitHub Actions

Optional iOS device signing on master: configure IOS_P12_B64, IOS_P12_PASSWORD and IOS_PROFILE_B64 as repository secrets. Use a Base64-encoded P12 including the private key, its password, and a Base64-encoded development or ad hoc profile for com.wushizip.apple. Only registered devices can install **wushiZIP-ios-arm64-signed**.

Push to master, open a pull request or select **Run workflow** in [Build wushiZIP](https://github.com/Wugitshi/wushiZIP/actions/workflows/build.yml). Download the standalone Windows setup EXE, Android ARM64 preview APK, Linux AMD64 DEB, macOS DMGs (Apple silicon and Intel, ad-hoc signed, not notarized) and unsigned iOS device IPA under **Artifacts**. The IPA requires an Apple certificate and provisioning profile before installation. The combined **wushiZIP-all-platforms** download includes SHA256SUMS.txt.

The preview uses a separate application ID and a new signing key per run. Back up its data before uninstalling an older preview. On master, the android-release environment can also provide ANDROID_KEYSTORE_B64 (Base64 of the original P12/JKS), ANDROID_KEY_ALIAS and ANDROID_KEY_PASSWORD. Partial configuration or a certificate mismatch fails the release step without removing the preview.

The Windows application is in [PC](PC/), the installer in [installer](installer/), and the Android application in [android](android/). Current development is based on the author’s 1.7.0 source. Historical versions are available through the [1.4.0](https://github.com/Wugitshi/wushiZIP/tree/1.4.0), [1.6.0](https://github.com/Wugitshi/wushiZIP/tree/1.6.0), and [1.7.0](https://github.com/Wugitshi/wushiZIP/tree/1.7.0) tags. The 1.7.0 tag also preserves earlier release and acceptance scripts.

## Build dependencies

**.NET packages** are restored through NuGet.

**[HatchZip](https://github.com/xevrion/hatchzip)** provides the archive backend. The Windows build downloads and verifies a pinned CLI release. The Android build compiles the ARM64 native library from pinned source using Rust and the Android NDK.

**Other build inputs** are prepared by GitHub Actions. The workflow fetches pinned Windows tools, builds RHash from source, and restores legacy Java and Android native inputs from the revision recorded in `scripts/build/build-inputs.json`, verifying them with SHA-256.

The source tree includes third-party source, licenses, icons, and regression fixtures.

## Archive tools

On iOS, macOS and Linux, create or browse WIM files, inspect DEB and DMG containers, import folders, and extract selected entries. On Apple platforms, search can add the other numbered parts in an authorized directory; the system file picker requires all parts. The archive tools can reuse files already imported. Linux also supports drag and drop, Ctrl+F, per-file passwords and advanced compression settings. The password book uses the Apple Keychain or an unlocked Linux Secret Service with libsecret-tools installed.

Quick checksums work on multiple files. To generate a UTF-8 manifest, select an algorithm and a folder. Verification accepts relative paths within that folder only (up to 100,000 entries and 32 MiB). Use the same algorithm and select the base folder on Apple, or place the manifest in the base folder on Linux.

On Apple and Linux, recovery and resumable jobs support unencrypted ZIP files. Reclaiming space in the archive browser truncates a private ZIP or ZIP64 copy, so there must initially be enough space for a complete copy.

Browse archive contents, extract selected entries, resume extraction with HatchZip, or recover readable entries from a damaged ZIP while preserving the original. In-place space reclamation is off by default and can modify the source archive. Use a recoverable copy when testing it. Android storage permissions and in-place truncation still need on-device verification.

## Acknowledgements

Thanks to the maintainers and contributors whose work supports wushiZIP’s archive processing, checksum tools, and format compatibility.

### Archive processing and checksums

| Project | Role in wushiZIP |
| --- | --- |
| **[HatchZip](https://github.com/xevrion/hatchzip)** | Resumable extraction and optional space reclamation |
| **[7-Zip ZS](https://github.com/mcmilk/7-Zip-zstd)** | Compression, extraction, and archive browsing |
| **[PeaZip](https://github.com/peazip/PeaZip)** | Additional archive formats and companion backends |
| **[Ratarmount](https://github.com/mxmlnkn/ratarmount)** | Indexing TAR-family archives and reading selected entries on demand |
| **[RHash](https://github.com/rhash/RHash)** | File checksums on Windows |

### Format and desktop compatibility

| Project | Role in wushiZIP |
| --- | --- |
| **[SteganographierGUI](https://github.com/cenglin123/SteganographierGUI)** | Reference for steganographic file compatibility |
| **[Apate](https://github.com/rippod/apate)** | Reference for MP4 container compatibility |
| **[NanaZip](https://github.com/M2Team/NanaZip)** | Reference for Windows file manager and context-menu compatibility |

Component sources and licenses are documented in the [third-party directory](third-party/) and the individual component directories.
