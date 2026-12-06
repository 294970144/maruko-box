# 构建与发布

构建脚本与安装包位于 `Installer-Inno/`，发布说明按版本归档。

## 构建与安装包

| 文件 | 职责 |
|------|------|
| `Installer-Inno/build.ps1` | 项目构建（自包含，无需预装 .NET 运行时） |
| `Installer-Inno/build-installer.ps1` | 生成 Inno Setup 安装包 |
| `Installer-Inno/release-notes-*.md` | 各版本发布说明 |

- 安装包为**自包含**构建，当前用户安装、**无需 UAC**、**无需 .NET 运行时**。
- 安装包**未做代码签名**，部分安全软件可能误报（哈希与官方编译产物一致，非被篡改，属已知现象）。
- 覆盖安装自动静默卸载旧版并清理已移除的旧文件。卸载**一律保留**用户数据（`config.json` / `session.json` / logs / Updates 缓存均位于 `%LOCALAPPDATA%\MarukoBox`，在 `{app}` 之外，卸载/覆盖从不触碰），**不再提供「删除个人数据」选项**（原卸载确认框已移除）。

## 发布说明索引

版本演进（发布说明文件）：

`v1.1.0` → `v1.2.0` → `v1.3.0` → `v1.4.0` → `v1.4.1` → `v1.5.0` → `v1.5.1` → `v1.6.0` → `v1.7.0` → `v1.7.1` → `v1.7.2` → `v1.7.4` → `v1.8.0` → `v1.10.3` → `v1.10.6` → `v1.10.7` → `v1.10.8` → `v1.11.0` → `v1.11.1`

> 注：`v1.9.0`–`v1.10.2` 为本地构建、未单独对外发布，其变更随 **v1.10.3** 一并发布。

### 关键版本亮点

- **v1.10.6**：侧栏拖拽重排改用 ListView 内置实现。
- **v1.10.8**：更新链路稳定性修复。
- **v1.11.0**：音频输出扩至 14 种格式 + copy；音频页改三栏布局。
- **v1.11.1**：启动发现新版推送系统通知（同版本最多 3 次）；修复多架构选包与 Gitee CDN 下载拦截。

## 发布配置

- 发布走 `Installer-Inno/build-installer.ps1 -Arch x64|arm64|x86` 命令行参数，不依赖 VS 的 PublishProfiles。
- `docs/screenshots/`：界面截图；`docs/icon.png`：应用图标。

## 下载源

- GitHub：`https://github.com/294970144/maruko-box/releases/latest`
- Gitee：`https://gitee.com/zhang-lin701442/maruko-box/releases`

每个版本提供 x64 与 ARM64 两个安装包；ARM64 仅做构建期架构与依赖验证。
