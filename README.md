# wushiZIP 1.7.1

[English](README.en.md)

当前整理版为 **1.7.1**，对应标签 [v1.7.1](https://github.com/Kinotern/wushiZIP/tree/v1.7.1)。此版本基于作者 1.7.0 源码完成目录、发布入口及云端构建整理。

开发分支支持 Windows、Android、iOS、macOS（Mac Catalyst）和 Linux 桌面。参见[五端功能对照](Apple/平台对照.md)和 [Apple 构建说明](Apple/README.md)。

## 查找文件

- Windows：在解压、压缩或校验码窗口按 **Ctrl+F**。默认检索用户目录，可改为指定目录或全部本地磁盘。双击添加，也可多选、定位文件和复制路径。
- Android：点击 **查找文件 · 选择搜索目录**，在系统选择器中授权文件夹，设置条件后点「查找」，勾选文件并添加。iOS 和 macOS 从「查找文件 · 选择目录」进入，默认补齐所选数字分卷的同目录分卷，可关闭。
- Linux：可拖入文件、文件夹或从「查找文件」添加。选择格式后点「压缩与加密」调整编码、密码和分卷；自解压 EXE 只能在 Windows 上运行。浏览可双击预览、按目录选择或正则查找，使用「加入选择」跨目录累积条目。解压与浏览默认补齐同目录数字分卷。

### Apple 与 Linux 归档工具

- 支持多文件快速校验和复制结果。选择算法后可在文件夹内生成包含子目录的校验清单。验证时选择同一算法，Linux 以清单所在目录为准，Apple 端另选授权目录。仅支持目录内的相对路径，清单限 32 MiB、100000 项。
- 支持 WIM 创建、目录浏览和选择提取。新增 CAB、ISO、AR、DEB、ARJ、CPIO、LZH、RPM、XAR、DMG、HFS、APFS、Ext、SquashFS 等原生读取入口。DMG 展示分区，DEB 展示控制和数据归档，需要另行打开内层。APK、JAR、IPA、EPUB 等按 ZIP 容器处理。
- 未加密 ZIP 可新建任务、暂停后继续，或尝试找回损坏 ZIP 中通过校验的文件。浏览 ZIP / ZIP64 时可选择逐步释放缓存，仍需先完整导入，只截短浏览副本。Linux 续解压保留任务直到成功导出，请预留快照、解压和导出空间。
- 密码本按名称手动保存和填入，可多选、删除、撤销上一步删除。iOS 和 macOS 使用系统钥匙串；Linux 需要 libsecret-tools 和已解锁的桌面密钥服务。

多个关键词用空格分隔，需全部命中。普通词为包含匹配，带 `*` / `?` 的词匹配整个名称，例如 `课程 *.zip` 或 `*.00?`。支持匹配路径、区分大小写、子目录和常见归档筛选。只搜索文件名和路径，不扫描文件内容。桌面索引仅保留在查找窗口内，文件变化后点「刷新」。Windows 和 Linux 显示前 2000 项，Android 和 Apple 显示前 500 项，结果过多时请缩小范围。

五端均可勾选「正则表达式」。此时整行是一个表达式，空格按原样匹配，无需在两侧加斜杠。默认不区分大小写，最多 1024 个字符。Android 使用 Java Pattern，其余平台使用 .NET Regex，部分高级语法有差异。

| 想找的文件 | 正则表达式 |
|---|---|
| ZIP、7Z 或 RAR | `\.(zip\|7z\|rar)$` |
| 以三位分卷号结尾，如 .001、.002 | `\.\d{3}$` |
| 以「课程」开头的 MP4 | `^课程.*\.mp4$` |

iOS 和 macOS 还可以在「归档工具」里从当前目录向下查找、全选匹配文件并导出。勾选「匹配相对路径」时，目录分隔符为 `/`。返回目录或重新查找都会保留勾选项。

## Android：修复 ZIP 的 CRC 错误

在「浏览归档 / 空间回收 / 恢复续解压」里选择「修复 ZIP 的 CRC 错误」，选择压缩包和保存位置，点「检查并另存 ZIP」。适用于中央目录可读的未加密 ZIP，支持存储、Deflate、Deflate64 和 BZip2。程序按原始长度和 CRC 核对文件；中央目录中的 CRC 损坏时，可用本地文件头或数据描述符中的独立记录复核。结果以存储方式重建，请为解压副本和新包预留空间。

若有损坏项，只导出通过校验的文件并生成「仅恢复完好文件.zip」和「CRC修复报告.txt」。缺失的原始数据需从备份或原下载地址恢复。若中央目录也已丢失，可改用「从损坏 ZIP 找回文件」。一键解压遇到可识别的 CRC 或文件头错误时会自动尝试另存完好文件，部分完成时保留原包。

## GitHub Actions

推送到 master、开启拉取请求，或在 [Actions → Build wushiZIP](https://github.com/Wugitshi/wushiZIP/actions/workflows/build.yml) 中点 **Run workflow**。五端并行构建，在运行页面的 **Artifacts** 区域分别下载：

- **wushiZIP-windows-x64**：包含程序和运行依赖的单文件安装器 wushiZIP-Setup.exe，上传前验证安装、升级和归档后端。
- **wushiZIP-android-arm64-preview**：独立包名的可安装测试版。每次构建使用临时签名，更换版本时可能需要先卸载旧测试版，注意备份应用内数据。
- **wushiZIP-android-arm64-signed**：仅 master 使用 android-release 环境的 ANDROID_KEYSTORE_B64（原始 P12/JKS 文件的 Base64）、ANDROID_KEY_ALIAS、ANDROID_KEY_PASSWORD。缺少全部配置时仅生成测试版；部分缺失、签名或证书校验失败会报错。
- **wushiZIP-ios-arm64-unsigned**：iPhone 真机 IPA，需重新签名。按 [Apple 签名说明](Apple/README.md) 配置证书和设备描述文件后，master 额外生成 **wushiZIP-ios-arm64-signed**，供已登记设备安装。
- **wushiZIP-mac-dmg**：Apple 芯片用 arm64，Intel 用 x64；本地签名，未公证。

- **wushiZIP-linux-amd64**：Ubuntu 24.04 x86-64 的自包含 DEB。下载解包后执行 `sudo apt install ./wushizip_*_amd64.deb`，从桌面菜单或 `wushizip` 启动。源码打包使用 .NET 11、Python 3、GCC/G++ 和 dpkg，运行 `bash Linux/package.sh`。

**wushiZIP-all-platforms** 汇集五端可用包及 SHA256SUMS.txt。正式 Android 签名失败不影响已验证的测试版。

Windows 应用源码在 [PC](PC/)，安装器在 [installer](installer/)，Android 源码在 [android](android/)。当前开发基于作者 1.7.0 源码。历史版本可通过 [1.4.0](https://github.com/Wugitshi/wushiZIP/tree/1.4.0)、[1.6.0](https://github.com/Wugitshi/wushiZIP/tree/1.6.0) 和 [1.7.0](https://github.com/Wugitshi/wushiZIP/tree/1.7.0) 标签查阅；1.7.0 标签中也保存了早期发布及验收脚本。

### Windows 上交叉打包 Linux 测试版

安装 .NET 11、Python 3.13 和 Zig 0.13（将 zig 加入 PATH 或设置 ZIG 为完整路径）。在仓库根目录执行下列命令，目标 DEB 文件需为新文件。此方式不执行 Linux 安装检查；正式构建由 Ubuntu 作业运行原生编译和安装测试。

~~~powershell
python scripts/build/restore_inputs.py apple --from-git
python scripts/build/restore_inputs.py apple
dotnet publish Linux/WushiZip.Linux.csproj -c Release -r linux-x64 --self-contained true -o artifacts/linux-cross/opt/wushizip -p:DebugType=None
python scripts/build/portable.py linux-x64 artifacts/linux-cross/libwzportable.so
python Linux/cross_deb.py artifacts/linux-cross ../Linux/wushizip_1.7.1_amd64.deb
~~~

## 构建依赖

**.NET** 依赖由 NuGet 还原。

**归档后端**使用 [HatchZip](https://github.com/xevrion/hatchzip)。Windows 下载并校验固定版本的 CLI，Android 使用 Rust 和 NDK 从锁定源码编译 ARM64 原生库。

**其余构建输入**由 GitHub Actions 准备，包括固定版本的 Windows 工具、从源码编译的 RHash，以及通过 `scripts/build/build-inputs.json` 锁定并按 SHA-256 校验的旧版 Java 和 Android 原生文件。

## 归档工具

本次更新加入归档浏览、选取文件提取、HatchZip 断点续解压和损坏 ZIP 的只读恢复。空间回收默认关闭，启用前请使用可恢复的副本验证。Android 的存储授权和原地截断仍需设备验证。

## 鸣谢

感谢这些开源项目的维护者和贡献者。wushiZIP 的归档处理、文件校验和格式兼容功能受益于他们的工作。

### 归档与校验

| 项目 | 在 wushiZIP 中的用途 |
| --- | --- |
| **[HatchZip](https://github.com/xevrion/hatchzip)** | 断点续解压与可选的空间回收 |
| **[7-Zip ZS](https://github.com/mcmilk/7-Zip-zstd)** | 压缩、解压和归档目录浏览 |
| **[PeaZip](https://github.com/peazip/PeaZip)** | 扩展压缩格式及配套后端 |
| **[Ratarmount](https://github.com/mxmlnkn/ratarmount)** | 为 TAR 系列归档建立索引，按需读取选中的文件 |
| **[RHash](https://github.com/rhash/RHash)** | Windows 端文件校验码计算 |

### 格式与桌面集成

| 项目 | 在 wushiZIP 中的用途 |
| --- | --- |
| **[SteganographierGUI](https://github.com/cenglin123/SteganographierGUI)** | 隐写文件的格式兼容参考 |
| **[Apate](https://github.com/rippod/apate)** | MP4 封装的格式兼容参考 |
| **[NanaZip](https://github.com/M2Team/NanaZip)** | Windows 文件管理器和右键菜单的兼容参考 |

随附组件的来源与许可证可在 [第三方目录](third-party/) 和各组件目录中查看。

密码本推荐 https://github.com/youyou-sudo/compressed_password_book 感谢提供suki~
