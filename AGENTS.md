# R5M-Launcher 开发与热更发布规范 (`AGENTS.md`)

> 本文档面向所有参与 `MRVN896/R5M-Launcher` 的开发者与 AI Agent。主游戏 Mod 与服务端仓库见 [`MRVN896/R5MRVN`](https://github.com/MRVN896/R5MRVN)。默认使用简体中文沟通。

---

## 1. 仓库结构

| 路径 | 职责 |
|---|---|
| `*.cs`、`app.manifest`、`r5m.ico` | R5M Launcher (.NET Framework 4.x WinForms) 启动器主体源码 |
| `r5m_platform/cs/` | 共享平台配置与连接客户端代码（随 `build.ps1` 一同编入启动器） |
| `build.ps1` | 零外部依赖构建脚本（锁定 `/langversion:5 /warn:4 /warnaserror+`，支持 `-PublicKeyFile` / `-DefaultSource` / `-Version`） |
| `dev-public-key.xml` | 默认内嵌 RSA-2048 公钥 XML（**仅公钥，严禁写入私钥**） |
| `tools/` | 脱敏通用签名与发布工具链（`generate_signing_keypair.py`、`publish_game_hotfix.py`、`publish_launcher_hotupdate.py`、`publish_mirrors.py`、`verify_channel_signature.py`、`.env.example`） |
| `publish.ps1`、`publish_p2p.py`、`upload_channel_metadata.ps1` | 完整包 P2P/离线频道构造与元数据上传工具 |
| `tests/`、`test_*.py`、`test_*.ps1` | 缓存释放、更新中断恢复、热更回滚与预检回归测试 |
| `.github/workflows/` | CI 编译安全扫描（`ci-build.yml`）与签名发版工作流（`publish-launcher-update.yml`、`publish-game-hotfix.yml`） |

---

## 2. 强制编码与构建铁律

1. **严格 C# 5 语法（`/langversion:5 /warn:4 /warnaserror+`）**：
   - **禁止**字符串插值 `$"..."`、`?.`、`??=`、`nameof()`、`=>` 方法体、`using var`、`switch` 表达式或外部 NuGet 依赖。
   - 任何代码改动交付前必须通过：
     ```powershell
     .\build.ps1 -OutputDirectory "<temp-outside-repo>"
     ```
2. **原生 DLL 白名单联动（`LocalGame.cs`）**：
   - 如 `MRVN896/R5MRVN` 升级了内置一方原生插件（`r5m.s30.bot_native`、`r5m.s30.teardown_fix`、`r5m.s30.diag_bridge`、`r5m.perf.turbo`、`r5m.mode.dual_br`、`r5m.s30.language_override`），需同步把新 DLL SHA-256 **追加**到 `LocalGame.cs`（保留旧版历史哈希以兼容升级过渡期）再编译发布新版启动器。
3. **热更规范校验（客户端与服务端双重强制）**：
   - `hotfix.json` `files.Count <= 512`，单文件 `< 512 MiB`，`notes.Length <= 20` 字符。
   - **严禁包含 `mods/mods.vdf`**（无论 `files` 还是 `delete`）或 `r5m.legacy.maps` / `desertlands_*` / `trust.json`。
   - 所有跨目录测试拷贝必须确保物理独立文件（`st_nlink == 1`，零硬链接 `os.link`）。

---

## 3. 安全与脱敏红线（公开仓库铁律）

- **绝不提交**任何私钥（`private.xml` / `*.pem` / PEM 私钥头）、对象存储密钥（`SecretId` / `SecretKey` / `AKID*`）、GitHub Token（`gho_*` / `ghp_*`）、SSH 私钥、服务器密码、`R5M_ROOM_MANAGER_SECRET` 或开发者本机路径。
- 一切内部源站主机名、SSH 账号、对象存储桶、私钥路径必须通过 CLI 参数、GitHub Repository Secrets 或仓库外的 `.env` 环境变量传入（模板见 [`tools/.env.example`](tools/.env.example)）。
- 推送前务必通过 `ci-build.yml` 同款正则安全扫描确认 **0 命中**。
- 测试产物、签名秘钥与静态输出目录均放在仓库目录之外，严禁 `git add -f` 提交临时生成文件或 `.exe`。

---

## 4. 两条发布通道速查

- **自建渠道（Fork 开发者）**：`tools/generate_signing_keypair.py` 生成离线密钥 -> `.\build.ps1 -PublicKeyFile ... -DefaultSource ...` 编译 -> `tools/publish_*.py --local-output <dir>` 输出静态包上传至 GitHub Releases / R2 / S3 / COS / Nginx。
- **官方协作渠道**：提交原子 PR 到 `main` -> 通过 `ci-build.yml` -> 合入后由管理员运行 GitHub Actions `publish-launcher-update.yml` / `publish-game-hotfix.yml`（或本机环境变量授权运行 `tools/publish_*.py --publish-ssh`）。
