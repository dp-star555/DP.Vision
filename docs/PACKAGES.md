# NuGet 包与私有包源

DP.Vision 以 NuGet 包的形式提供给下游仓库（DP.LabelInspection、DP.WorkFlow），下游按包引用，
不再要求把几个仓库克隆到固定的同级目录。

## 发包

- `src/` 下每个工程一个包（包名 = 工程名），附 `.snupkg` 调试符号和 SourceLink，调试时可以单步进入 DP.Vision 源码。
- 测试、示例、工具不打包。
- 版本号：
  - 本地构建：`0.2.0-dev`（不发布）。
  - 合并到 main 且 CI 全部通过后：自动发 `0.2.0-preview.<CI 运行号>`。
  - 打 `v0.2.0` 这样的标签：发正式版 `0.2.0`。下一轮开发把 `Directory.Build.props` 里的 `VersionPrefix` 改成 `0.3.0`。
- HALCON 工程发包时用 nuget.org 上 MVTec 官方的 `MVTec.HalconDotNet`（版本见 `DPHalconNuGetVersion`，对应 HALCON 23.11）编译，
  包里不带 HALCON 本体：运行机器仍需安装同版本 HALCON 和许可证。本地手动打包：
  `dotnet pack DP.Vision.sln -c Release -p:DPHalconFromNuGet=true -o artifacts/packages`

## 部署包源（一次性）

包源是自己服务器上的 [BaGetter](https://github.com/bagetter/BaGetter)（Docker），由 Caddy 自动申请 HTTPS 证书；
浏览和下载都需要用户名密码。配置在 `deploy/nuget-feed/`。

1. 域名（例如 `nuget.diphub.top`）加一条 A 记录指向服务器；防火墙放行 80、443。
2. 在服务器上为部署准备一个 SSH 密钥对，把公钥加入部署用户的 `~/.ssh/authorized_keys`（该用户要能运行 `docker`，或有免密 sudo）。
3. DP.Vision 仓库 Settings → Secrets and variables → Actions：
   - Secrets：`FEED_SSH_HOST`（服务器 IP 或域名）、`FEED_SSH_USER`、`FEED_SSH_KEY`（私钥全文，也可以叫 `AL_SSH_KEY`）、可选 `FEED_SSH_PORT`、
     `NUGET_API_KEY`（推包密钥，随便生成一串长随机字符）、`FEED_READ_USER`、`FEED_READ_PASSWORD`（下载用的账号密码）。
   - Variables：`FEED_DOMAIN`（如 `nuget.diphub.top`）、`NUGET_FEED_URL`（`https://nuget.diphub.top/v3/index.json`）。
4. Actions → Deploy NuGet feed → Run workflow。服务器 80/443 已被 nginx 占用时取消勾选 Caddy，
   按 `deploy/nuget-feed/nginx-site.conf.example` 配置反向代理。重复运行即更新 BaGetter 并重启。
5. 之后每次合并到 main，CI 自动把包推到包源；也可以在浏览器打开 `https://<域名>/` 查看已发布的包。

## 下游使用

下游仓库的 `NuGet.Config` 里登记包源 `dp`，第一次还原时输入账号密码：

- Visual Studio：第一次还原时会弹窗要求输入，勾选记住即可。
- 命令行（每台电脑一次）：
  `dotnet nuget add source https://<域名>/v3/index.json --name dp --username <用户名> --password <密码>`
  （写进用户级配置 `%AppData%\NuGet\NuGet.Config`，Windows 上密码加密保存，不会进仓库）
- 下游 CI：用仓库 Secrets 里的同一组账号密码在还原前执行上面的命令（Linux 上加 `--store-password-in-clear-text`）。
