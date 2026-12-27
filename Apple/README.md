# wushiZIP 1.7.1 Apple 端

当前显示版本为 1.7.1，iOS 与 Mac Catalyst 内部版本号为 173，对应仓库标签 v1.7.1。

Apple 端采用 .NET MAUI 单项目，目标为 iOS 和 Mac Catalyst；共享归档代码位于 WushiZip.Core，UI 和 Apple 文件导入/分享接口位于 WushiZip.App，并复用用户选定的应用图标。PC 版 WPF 和现有 Java/Windows 子进程后端没有被直接复用。构建中间文件和输出统一写入仓库根目录的 `artifacts/apple/`。

## 当前可用范围

- 从系统文件选择器导入，移除和清空列表会清理对应的缓存副本。密码优先级：单独密码、ENC 专用密码（仅 .enc）、统一密码。同组分卷只需设置一次，密码冲突时会提示。
- 7Z / Windows 自解压 EXE：创建 LZMA 归档，设密码时以 7zAES 加密内容和文件名。EXE 内嵌校验过的 7-Zip 模块，在 Windows 运行；Apple 端可浏览、解包，不执行 EXE。
- ENC：创建、浏览、解压 Paranoia / SSE v3 和 v4。支持 AES、RC6、Serpent、Blowfish、Twofish、GOST、Blowfish-448 和 Threefish。输入密码后才可创建；导出前验证完整性。
- ZIP 和三种 MP4（Steganographier、Steganographier ZArchiver、Apate）可使用 UTF-8 密码和 AES-256 加密 ZIP 内容。视频封面与 ZIP 文件名不加密。可更换或重置封面；未指定时前两种使用内置封面，Apate 使用简短文件头。
- 除自解压 EXE 外，创建时可设置分卷大小（如 100M、1G，最小 1 KiB）。分享时一起保存所有 .001、.002 等文件。批量解压或归档浏览时选齐数字分卷，自动排序并合并，检查缺号和重复编号。浏览时一次选一组。不等同于原生 .z01 或 .part1.rar 多卷格式。
- 创建 ZIP、TAR、TAR.GZ、TAR.BZ2、TAR.ZST；单文件还可以创建 GZ、BZ2、ZST。ZIP、GZ、TAR.GZ、ZST、TAR.ZST 提供快速、标准和高压缩率三档。取消或失败时清理未完成的压缩文件。
- 解压以上格式以及 7Z、RAR、TAR.XZ、TAR.LZip、XZ、LZip。加密 ZIP、7Z、RAR 可输入密码解压；具体支持情况取决于归档采用的算法。解压有路径检查、50 GiB 输出限制和 100,000 个条目上限。
- 归档工具按文件夹和页浏览，每页 30 项。点名称进入目录，勾选可跨页和跨目录保留，支持整目录勾选后排除部分文件。归档先复制到临时缓存，不需要把全部内容解压到磁盘。切换归档或退出浏览时释放副本，取消导出会清理本次输出。
- 可直接读取文件流，计算并复制 SHA-256、SHA-512、SHA-1、MD5、CRC-32 校验码。
- 未加密 ZIP 可新建、暂停或选择已有任务继续。任务保留一份快照，逐个核对已完成文件的长度与 CRC-32，全部完成后删除快照。
- 从目录可读的未加密 ZIP 恢复完好文件：跳过无法解码或校验失败的条目，保留原包。不能重建丢失的中央目录或找回已经丢失的数据。
- 浏览小于 4 GiB 的普通未加密 ZIP 时，可选择解压整个包并逐步释放浏览缓存。按本地记录从后向前解压，每项通过校验后截短应用的缓存副本。原包保持完整，开始时仍需完整副本的空间。该模式不支持续解压、分卷和 ZIP64。

结果保存在应用沙盒，可通过系统分享面板导出。应用内浏览不挂载系统目录。合并分卷或打开加密容器需要临时空间。密码只用于当前操作和列表，未移植 PC 密码本。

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

## 构建

需要 .NET 11 SDK 11.0.101、.NET MAUI 11.0.20、iOS 与 Mac Catalyst workloads、相匹配的 Xcode 和 Apple SDK。

Windows 可完成 Apple 目标的托管代码编译检查；`dotnet build`/`dotnet publish` 可以生成平台目标 DLL、依赖及运行时支持文件，但不会生成可安装的 `.app` 或 `.ipa`。本机验证结果也确认 Windows 没有 `xcodebuild`/`xcrun`，因此最终 Apple SDK 链接和 app bundle 生成必须在 macOS/Xcode 环境完成。

构建命令示例：

    cd Apple
    dotnet workload install maui-ios maui-maccatalyst
    bash build-apple.sh

脚本目标产物：arm64/x64 Mac Catalyst .app ZIP 与 ad-hoc 签名 DMG、iOS Simulator ARM64 ZIP、iOS 真机架构未签名 IPA，及 SHA256SUMS。未签名 IPA 不能直接安装到 iPhone；正式分发和公证需要持有者的 Apple 证书与描述文件。Mac 当前不进行 Apple 公证。

GitHub Actions 的 [Build wushiZIP 工作流](../.github/workflows/build.yml) 在 macOS 上运行上述脚本。成功后可在该次运行的 Artifacts 区域分别下载 Mac DMG 和 iOS 真机未签名 IPA。 同一页面的 `wushiZIP-all-platforms` 包含全部平台的产物。
