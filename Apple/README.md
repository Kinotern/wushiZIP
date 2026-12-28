# wushiZIP 1.7.1 Apple 端

当前显示版本为 1.7.1，iOS 与 Mac Catalyst 内部版本号为 175。

Apple 端采用 .NET MAUI 单项目，目标为 iOS 和 Mac Catalyst；共享归档代码位于 WushiZip.Core，UI 和 Apple 文件导入/分享接口位于 WushiZip.App，并复用用户选定的应用图标。PC 版 WPF 和现有 Java/Windows 子进程后端没有被直接复用。构建中间文件和输出统一写入仓库根目录的 `artifacts/apple/`。

## 当前可用范围

- iPhone、iPad 和 Mac 上点「添加文件」选单个文件，点「多选 / 分卷」同时添加多个文件。大文件在后台复制，主页显示进度，可取消当前导入。分卷按原始目录分组。也可以从「文件」或 Finder 的打开方式选择 wushiZIP，切回主页后导入。
- 如果系统文件提供方无法直接打开，先把文件下载到本机，再点「查找文件 · 选择目录」授权所在文件夹，从搜索结果中添加。导入需要能容纳所选文件的缓存空间。

- 「查找文件」只检索系统选择器授权目录中的文件。可按名称、最近修改或大小排序显示的前 500 项，支持多选、全选、复制路径和取消导入。添加时显示当前文件、序号、百分比和读取量；取消或读取不完整会清理本次导入的临时副本。
- 在「归档工具」进入目录后，可查找本目录及下级目录的文件。默认查文件名，勾选「匹配相对路径」后可用 `^资料/.*\.pdf$` 找到资料目录下的 PDF。查找仅使用已读取的目录信息。「全选匹配项」覆盖所有结果页；换条件或返回目录后保留选择，点「清空选择」可重新开始。
- 两处查找都支持关键词、通配符和正则。勾选「正则表达式」后整行按 .NET 正则解析，最长 1024 字符，单次匹配超时为 100 毫秒。例如 `\.\d{3}$` 匹配数字分卷。

- 从系统文件选择器导入，移除和清空列表会清理对应的缓存副本。密码优先级：单独密码、ENC 专用密码（仅 .enc）、统一密码。同组分卷只需设置一次，密码冲突时会提示。
- 7Z：直接使用仓库中的 7-Zip ZS 原生处理器，支持 LZMA2、LZMA、PPMd、Copy、BZip2、Deflate、Deflate64、FLZMA2、ZSTD、Brotli、LZ4、LZ5、Lizard。可设置质量、字典、线程、固实大小、预处理和文件名加密。加密选项为 AES256、XChaCha20、XChaCha20-Poly1305、AXP、AXA、XAA；扩展算法需要兼容的解压器。
- Windows 自解压 EXE：使用经过校验的 7z.sfx，支持 LZMA2、FLZMA2、LZMA、Copy、PPMd 和 ZSTD，不提供 Swap2/Swap4。Apple 端可创建、浏览和解包，运行 EXE 需要 Windows。
- ENC：创建、浏览、解压 Paranoia / SSE v3 和 v4。支持 AES、RC6、Serpent、Blowfish、Twofish、GOST、Blowfish-448、Threefish、Shacal-2 和 Paranoia Cascade。先生成未加密的内层 ZIP，再加密整个归档，验证通过后才解包。
- ZIP、ZIPX、ENC 和视频的内层 ZIP 可选 Deflate、Copy、Deflate64、BZip2、LZMA、PPMd、ZSTD、XZ。ZIP 和视频支持 AES-256，密码编码默认 UTF-8，另可选 GBK、GB18030、Shift_JIS、Big5、UTF-16/32 大小端、EUC-KR、Windows-1252、IBM437、ISO-8859-1。密码最长 99 个编码字节，解压和预览要选与压缩时一致的编码。ENC 密码格式由 SSE 固定。
- 视频格式：Steganographier MP4、MP4 ZArchiver、Apate MP4 和 MKV 单 ZIP 附件。视频封面与 ZIP 文件名不加密。可更换或重置封面；未指定时 Apate 使用简短文件头，其余使用内置封面。MKV 目前要求封面没有现成附件。
- 除自解压 EXE 外，创建时可设置分卷大小（如 100M、1G，最小 1 KiB）。分享时一起保存所有 .001、.002 等文件。批量解压或归档浏览时选齐数字分卷，自动排序并合并，检查缺号和重复编号。浏览时一次选一组。不等同于原生 .z01 或 .part1.rar 多卷格式。
- 可创建普通 TAR、TAR.LPAQ1，以及 GZ、BZ2、XZ、ZST、Brotli、LZ4、LZ5、Lizard 的单文件流和 TAR 组合。LPAQ1 的可用内存级别按设备内存限制。
- 解压以上格式以及 7Z、RAR、TAR.XZ、TAR.LZip、XZ、LZip。加密 ZIP、7Z、RAR 可输入密码解压；具体支持情况取决于归档采用的算法。解压有路径检查、50 GiB 输出限制和 100,000 个条目上限。
- 归档工具按文件夹和页浏览，每页 30 项。点名称进入目录，勾选可跨页和跨目录保留，支持整目录勾选后排除部分文件。归档先复制到临时缓存，不需要把全部内容解压到磁盘。切换归档或退出浏览时释放副本，取消导出会清理本次输出。
- 普通 TAR 通过偏移索引按需导出。支持预览 512 MiB 以内的常用文档、图片、音视频。重复打开同一个文件会复用预览；切换文件、修改密码或编码、退出归档时清理预览缓存。
- 归档工具可以直接选择待处理列表中的归档或数字分卷，也可从系统选择器重新添加。浏览列表中的归档时使用该组的单独密码、ENC 专用密码或统一密码。恢复和新建续解压任务也可以使用列表中的 ZIP 分卷。
- 可多选文件，快速查看和复制 54 种校验码。生成文件夹清单时在所选目录创建 checksums.算法名，包含子目录，不覆盖已有清单。验证时先选相同算法与清单，再选对应的文件夹。清单限 32 MiB、100000 项，使用 UTF-8 相对路径，不允许访问上级目录或符号链接。
- 未加密 ZIP 可新建、暂停或选择已有任务继续。任务保留一份快照，逐个核对已完成文件的长度与 CRC-32，全部完成后删除快照。
- 未加密 ZIP 恢复：中央目录可读时跳过损坏条目；目录丢失时按本地文件头顺序读取，遇到无法辨认的记录时停止。只发布通过长度和 CRC 校验的文件，原包保留。
- 浏览未加密 ZIP / ZIP64 时可选择逐步释放浏览缓存。先核对目录、偏移和边界，再按本地记录从后向前解压，每项通过校验后截短缓存副本。原包保持完整，开始时仍需完整副本的空间。此模式不支持续解压和原生跨盘 ZIP。
- 支持添加整个文件夹压缩，保留空目录。使用「查找文件」可在已授权目录中自动补齐同一组数字分卷，普通文件选择器仍需选齐。WIM 支持创建、浏览和选择提取，不提供压缩级别和加密设置。

结果保存在应用沙盒，可分享文件，或点「保存到文件夹」保留目录层次。应用内浏览不挂载系统目录。合并分卷或打开加密容器需要临时空间。密码本使用 SecureStorage，在有钥匙串访问权限时可保存带名称的密码、手动填入、批量删除和撤销上一步删除。不自动尝试密码。

## 核心回归测试

在 Apple 目录运行：

    python3 ../scripts/build/restore_inputs.py apple
    dotnet run --project WushiZip.Tests/WushiZip.Tests.csproj -c Release

测试临时创建样本，覆盖格式往返、分卷、目录选择、加密 EXE、MP4、认证失败、空文件、暂停续解压、损坏项恢复、缓存释放及取消清理。可另外用本机 7-Zip 创建四个互操作样本后传入样本目录，验证传统加密 ZIP、AES ZIP、加密目录的 7Z 和 Deflate ZIP：

    mkdir -p ../artifacts/apple/compat-check
    7z a -tzip -mem=ZipCrypto -pSampleApple42 ../artifacts/apple/compat-check/legacy.zip global.json
    7z a -tzip -mem=AES256 -pSampleApple42 ../artifacts/apple/compat-check/aes.zip global.json
    7z a -t7z -mhe=on -p测试テスト42 ../artifacts/apple/compat-check/multi.7z global.json
    7z a -tzip ../artifacts/apple/compat-check/deflate.zip README.md global.json
    dotnet run --project WushiZip.Tests/WushiZip.Tests.csproj -- ../artifacts/apple/compat-check

在仓库根目录使用 Windows 安装后的 tools/enc 做双向 ENC 互测。先从 Apple 目录运行 Release 测试并带上 --export ../artifacts/apple/interop-zs 参数；然后在根目录执行：

    python tests/portable/enc_interop.py artifacts/install-check/installed/tools/enc
    python tests/portable/enc_interop.py artifacts/install-check/installed/tools/enc --check-inner artifacts/apple/interop-zs

第一条核对 SSE v3/v4 全部 20 个组合；第二条独立解密并检查实际 ZIP 压缩方法及文件完整性。SHACAL-2 的前向分组操作移植自仓库安卓端 Bouncy Castle Shacal2Engine.java，级联顺序与 EncEncoder.java 相同，授权见 [Bouncy Castle](WushiZip.Core/BouncyCastle.LICENSE.md)。

## 构建

需要 .NET 11 SDK 11.0.101、.NET MAUI 11.0.20、iOS 与 Mac Catalyst workloads、相匹配的 Xcode 和 Apple SDK。

Windows 可完成 Apple 目标的托管代码编译检查；`dotnet build`/`dotnet publish` 可以生成平台目标 DLL、依赖及运行时支持文件，但不会生成可安装的 `.app` 或 `.ipa`。本机验证结果也确认 Windows 没有 `xcodebuild`/`xcrun`，因此最终 Apple SDK 链接和 app bundle 生成必须在 macOS/Xcode 环境完成。

构建命令示例：

    cd Apple
    dotnet workload install maui-ios maui-maccatalyst
    bash build-apple.sh

脚本目标产物：arm64/x64 Mac Catalyst .app ZIP 与 ad-hoc 签名 DMG、iOS Simulator ARM64 ZIP、iOS 真机架构未签名 IPA，及 SHA256SUMS。未签名 IPA 不能直接安装到 iPhone；正式分发和公证需要持有者的 Apple 证书与描述文件。Mac 当前不进行 Apple 公证。

GitHub Actions 的 [Build wushiZIP 工作流](../.github/workflows/build.yml) 分别运行 bash Apple/build-apple.sh macos 和 bash Apple/build-apple.sh ios。在 Artifacts 区域下载 Mac DMG 和 iOS 真机未签名 IPA。无参数本地构建还会生成模拟器 ZIP。

如需直接安装到已登记的 iPhone，在仓库 Settings → Secrets and variables → Actions 中配置 IOS_P12_B64（包含证书和私钥的 P12 的 Base64）、IOS_P12_PASSWORD（P12 密码）和 IOS_PROFILE_B64（匹配 com.wushizip.apple 和设备的开发或 Ad Hoc 描述文件的 Base64）。master 的非 PR 构建额外生成 wushiZIP-ios-arm64-signed。仅使用明确 App ID 的描述文件；不支持通配符和 App Store 描述文件。签名失败时仍能下载未签名 IPA。
