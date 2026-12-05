# R5M-Launcher 发布与签名工具链（`tools/`）

本目录提供一套与具体服务器和私钥完全解耦的通用签名发布脚本（基于 Python 3 标准库 + Windows `.NET RSACryptoServiceProvider` / OpenSSL），支持以下两种分发模式：

1. **纯静态输出模式（`--local-output <dir>`，无需 SSH）**：生成符合 R5M 协议的静态目录结构，直接上传至 **GitHub Releases / Cloudflare R2 / AWS S3 / 腾讯云 COS（`public-read`）/ 任意 Nginx 静态站**。
2. **源站推送模式（`--publish-ssh`）**：通过环境变量或 CLI 传入源站 SSH 与可选 `rclone` 目标，自动将大体积内容寻址 blob 同步至对象存储（`--s3-acl public-read`）并原子写入签名清单。

---

## 快速上手（自建独立通道）

### 1. 生成离线 RSA-2048 密钥对

```bash
python tools/generate_signing_keypair.py --out-dir ../r5m-signing-keys
```

产物说明（**私钥严禁提交到任何 Git 仓库**）：
- `public.xml`：通过 `.\build.ps1 -PublicKeyFile` 编译进启动器内嵌资源 `R5M.UpdatePublicKey`。
- `private.xml`：离线 `.NET XML` 私钥。
- `private.pem`：标准 PKCS#8 PEM 私钥，可直接写入 GitHub Repository Secrets `R5M_SIGNING_PRIVATE_KEY_PEM`。

### 2. 编译自定义通道启动器 EXE

```powershell
.\build.ps1 `
  -OutputDirectory "..\r5m-dist\launcher-v1.0.0" `
  -PublicKeyFile "..\r5m-signing-keys\public.xml" `
  -DefaultSource "https://<your-domain>/channel/v1/catalog.json" `
  -Version "1.0.0"
```

### 3. 生成并签名启动器热更静态包

```bash
python tools/publish_launcher_hotupdate.py \
  --exe "../r5m-dist/launcher-v1.0.0/R5M Launcher.exe" \
  --version 1.0.0 \
  --notes "首个自建通道版本" \
  --channel v1 \
  --key "../r5m-signing-keys/private.pem" \
  --channel-base-url "https://<your-domain>" \
  --blob-base-url "https://<your-cdn-or-bucket-host>" \
  --local-output "../r5m-static-site"
```

输出文件可直接部署到静态服务器 / CDN：
- `channel/v1/launcher.json` + `launcher.json.sig`
- `downloads/launcher/<sha256>.exe`
- `downloads/R5M-Launcher.exe` + `R5M-Launcher.exe.sha256`

### 4. 生成并签名游戏增量热更静态包

```bash
python tools/publish_game_hotfix.py \
  --id 20261205-hf1 \
  --version 1.0.1 \
  --notes "修复客户端脚本与配置" \
  --patch-dir "../my-patch-overlay" \
  --base-hotfix "https://<your-domain>/channel/v1/hotfix.json" \
  --channel v1 \
  --key "../r5m-signing-keys/private.pem" \
  --blob-base-url "https://<your-cdn-or-bucket-host>" \
  --local-output "../r5m-static-site"
```

热更发布规则：
- **仅保留一条硬性限制：禁止包含 `mods/mods.vdf`**（`--patch-dir` 自动跳过，`--file` / `--delete` 显式拒绝；`client_s30.dll` 运行期自行维护该文件，纳入热更会导致循环假更新或误删客户端 Mod 列表）。

### 5. 签名复核工具

```bash
python tools/verify_channel_signature.py \
  --payload "../r5m-static-site/channel/v1/hotfix.json" \
  --public-key "../r5m-signing-keys/public.xml"
```

### 6. 发布镜像加速清单 (`mirrors.json`)

```bash
python tools/publish_mirrors.py \
  --mirror-id primary-cdn \
  --mirror-name "主下载节点" \
  --mirror-base-url "https://<your-cdn-or-bucket-host>/p2p-v1/app/" \
  --key "../r5m-signing-keys/private.pem" \
  --local-output "../r5m-static-site"
```

---

## GitHub Actions Secrets 填写步骤

在仓库 **Settings -> Secrets and variables -> Actions -> New repository secret** 中按需添加：

| Secret 名称 | 是否必填 | 填写内容 |
|---|---|---|
| `R5M_SIGNING_PRIVATE_KEY_PEM` | **必填** | `generate_signing_keypair.py` 生成的 `private.pem` 完整原文 |
| `R5M_PUBLIC_KEY_XML` | 可选 | 对应公钥 `public.xml` 内容（留空时回退用仓库 `dev-public-key.xml`） |
| `R5M_PUBLISH_SSH_HOST` / `USER` / `KEY` | `custom-origin` 必填 | 源站主机/用户及部署 SSH 私钥 |
| `R5M_PUBLISH_SSH_KNOWN_HOSTS` | 可选 | 预置 OpenSSH `known_hosts`（留空则按临时 `known_hosts` 执行 `accept-new`） |
| `R5M_REMOTE_WEB_ROOT` / `R5M_REMOTE_DB_PATH` | 可选 | 源站静态根目录或 SQLite 通道数据库路径 |
| `R5M_RCLONE_REMOTE` / `R5M_RCLONE_CONFIG` | 可选 | 对象存储 rclone 远端前缀与配置路径 |
