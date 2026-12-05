# R5M Launcher (`MRVN896/R5M-Launcher`)

**R5M Launcher** 是面向 **Apex Legends S30.1 (R5M)** 的轻量化 `.NET Framework 4.x` (WinForms, **C# 5**) 桌面启动器与全套 RSA-2048 签名热更新分发工具链（主 Mod 与客户端/服务端源码仓库见 [`MRVN896/R5MRVN`](https://github.com/MRVN896/R5MRVN)）。

---

## 核心能力

- **游戏客户端托管与关联**：支持 `small` / `standard` / `full` / `c2` / `lite` 频道下载、断点续传、SHA-256 校验、本地已有游戏目录关联与原生安装包（`Tournament Map Host.exe`）按需物化。
- **P2P + 多线程高速镜像下载**：支持 signed `mirrors.json` 多节点切换、6 线程 Range 分片、自适应 CDN/直连回退（`Feed.cs`、`MultiThreadHttpDownloader.cs`、`P2pEngine.cs`）。
- **RSA-2048 签名安全机制**：所有清单（`catalog.json`、`hotfix.json`、`launcher.json`、`mirrors.json`、`voicepacks.json`）均须附带离线 RSA-2048 SHA-256 签名（`.sig`），启动器使用编译期嵌入的 `R5M.UpdatePublicKey` 公钥验签后才允许落盘执行。
- **游戏差量热更与一键回滚**：支持差量文件更新、`reaper_ctl trust-add` 原生模块联动信任与最近一次热更原子回滚（`GameHotfix.cs`）。
- **启动器自更新**：校验 `launcher.json(.sig)` 与 PE SHA-256，支持 `--check-launcher-update`、`--check-hotfix`、`--apply-hotfix`、`--rollback-status`、`--rollback-hotfix` 等全套 CLI。

---

## 本地构建（Windows x64，零外部包依赖）

系统自带 Windows `.NET Framework 4.x` 的 `csc.exe` 即可直接编译（严格锁定 **`/langversion:5 /warn:4 /warnaserror+`**）：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1 -OutputDirectory "D:\r5m_build\launcher"
```

可选构建参数：
- `-PublicKeyFile <path.xml>`：嵌入自定义 RSA-2048 公钥 XML（默认 `dev-public-key.xml`）。
- `-DefaultSource <url>`：覆盖内置默认 `catalog.json` 地址（默认 `https://r5mrvn.com/channel/v1/catalog.json`；也可在运行期通过环境变量 `R5M_CHANNEL_URL` 或 EXE 同级目录 `launcher.defaults.json` 覆盖）。
- `-Version <X.Y.Z>`：临时覆写程序集版本号，使 `R5M Launcher.exe --version` 与发布清单一致。
- `-P2pEngineFile <r5m_p2p.exe>`：可选内嵌 `r5m_p2p.exe` 压缩资源。

---

## 两条热更新发布通道

### 通道一：外部开发者自建独立通道（Fork + 换公钥/域名 + 静态托管）

外部开发者无需访问任何官方服务器即可完整二开启动器并自主分发客户端/启动器热更：

1. **生成自己的离线 RSA-2048 密钥对**（私钥严禁提交到 Git）：
   ```bash
   python tools/generate_signing_keypair.py --out-dir ../r5m-keys
   ```
2. **自定义通道配置修改点**（无需改核心逻辑即可生效）：
   - **方法 A（免改源码，推荐）**：编译时传入 `-PublicKeyFile ..\r5m-keys\public.xml -DefaultSource https://<your-domain>/channel/v1/catalog.json`，或在 EXE 同目录放置 `launcher.defaults.json`：
     ```json
     {
       "Source": "https://<your-domain>/channel/v1/catalog.json",
       "Tier": "small"
     }
     ```
   - **方法 B（源码修改点速查）**：
     - `dev-public-key.xml`：默认编译嵌入的 RSA 公钥 XML（`LauncherService.cs` 通过 `R5M.UpdatePublicKey` 读取）。
     - `LauncherService.cs`（`ResolveDefaultSource()`）：默认 `Source` 地址及 `R5M_CHANNEL_URL` / `launcher.defaults.json` / `settings.json` 优先级。
     - `Feed.cs`（`TryBuildMainlandDirectUri()`）：仅在域名为 `r5mrvn.com` 时启用直连备用路由；自定义域名自动走自身 HTTPS 路由。
     - `LauncherUpdater.cs` & `GameHotfix.cs`：分别消费 `<Source 同级目录>/launcher.json(.sig)` 与 `hotfix.json(.sig)`。
     - `LocalGame.cs`（`SoloLocalLaunchPlan` / `OnlineMenuLaunchPlan`）& `LogUploadService.cs`：默认联机服与诊断上报 URL（支持环境变量 `R5M_MATCH_SERVER` / `R5M_DIAG_REPORT_URL`）。
3. **生成静态签名产物并上传（GitHub Releases / Cloudflare R2 / S3 / 腾讯云 COS / Nginx）**：
   - 使用 [`tools/publish_launcher_hotupdate.py`](tools/publish_launcher_hotupdate.py) `--local-output <dir>` 发布启动器热更；
   - 使用 [`tools/publish_game_hotfix.py`](tools/publish_game_hotfix.py) `--local-output <dir>` 发布游戏差量热更；
   - 使用 [`tools/publish_mirrors.py`](tools/publish_mirrors.py) `--local-output <dir>` 发布高速下载镜像配置；
   - 详见 [`tools/README.md`](tools/README.md)。

### 通道二：R5MRVN 官方协作通道（PR + GitHub Actions / 授权发布）

1. **源码修改协作**：从 `main` 拉取特性/修复分支提交 PR（CI 自动运行 `ci-build.yml` 检查 `/warn:4 /warnaserror+`、单测及密钥泄露扫描）。
2. **GitHub Actions 安全发版（推荐）**：合入 `main` 后在 GitHub 仓库的 **Settings -> Secrets and variables -> Actions -> New repository secret** 填入：
   - **必填**：`R5M_SIGNING_PRIVATE_KEY_PEM`（粘贴 `generate_signing_keypair.py` 生成的 `private.pem` 完整内容，用于签名）
   - **可选**：`R5M_PUBLIC_KEY_XML`（生产公钥 XML）、`R5M_PUBLISH_SSH_HOST` / `R5M_PUBLISH_SSH_USER` / `R5M_PUBLISH_SSH_KEY` / `R5M_REMOTE_WEB_ROOT` / `R5M_REMOTE_DB_PATH` / `R5M_RCLONE_REMOTE` / `R5M_RCLONE_CONFIG`（仅 `publish_target=custom-origin` 需要）
   随后可在 **Actions** 触发：
   - `.github/workflows/publish-launcher-update.yml`（`workflow_dispatch`）
   - `.github/workflows/publish-game-hotfix.yml`（`workflow_dispatch`）
3. **授权维护者本地发版**：按 [`tools/.env.example`](tools/.env.example) 在仓库外设置环境变量，调用 `tools/publish_*.py --publish-ssh`（详见 [`tools/README.md`](tools/README.md)）。

---

## 热更发布规则与清单格式

- **频道文件清单**（均位于 `<channel-base>/channel/v1/`，每份均配套 `.sig` UTF-8 Base64 RSA-2048 签名）：
  - `catalog.json(.sig)` — 主安装档位与可选扩展清单
  - `hotfix.json(.sig)` — 游戏差量文件更新（`files` 与可选 `delete` 数组）
  - `launcher.json(.sig)` — 启动器自更新清单（`schema: 1`, `version`, `size`, `sha256`, `url`, `notes`）
  - `mirrors.json(.sig)` — 高速 CDN / COS 镜像清单
  - `voicepacks.json(.sig)` — 语音包清单
- **热更发布规则**：
  - **仅保留一条硬性限制：禁止包含 `mods/mods.vdf`**（无论 `files` 还是 `delete`；`tools/publish_game_hotfix.py` 在 `--patch-dir` 中会自动跳过，`--file` / `--delete` 中会直接拒绝）。`client_s30.dll` 每次启动都会重写该文件，纳入热更会导致假更新死循环或误删加载表。

---

## 运行回归测试

```powershell
# 缓存释放与离线签名回归
.\tests\test_cache_release.ps1

# 发布前检查
.\test_preflight.ps1

# 启动器与游戏热更 / 回滚闭环测试（自动使用系统 TEMP 或 R5M_WORK_ROOT）
python .\test_update.py
python .\test_hotfix_rollback.py
```
