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

包源是自己服务器上的 [BaGetter](https://github.com/bagetter/BaGetter)（Docker），由 Caddy 提供 HTTPS；
浏览和下载都需要用户名密码。配置在 `deploy/nuget-feed/`。

1. 域名（例如 `nuget.diphub.top`）加一条 A 记录指向服务器；防火墙放行 80、443。
2. 在服务器上为部署准备一个 SSH 密钥对，把公钥加入部署用户的 `~/.ssh/authorized_keys`（该用户要能运行 `docker`，或有免密 sudo）。
3. DP.Vision 仓库 Settings → Secrets and variables → Actions → Secrets，加 4 个：
   `AL_SSH_KEY`（或 `FEED_SSH_KEY`，部署私钥全文）、`NUGET_API_KEY`（推包密钥，自定一串长随机字符）、
   `FEED_READ_USER`、`FEED_READ_PASSWORD`（下载用的账号密码）。
   域名默认 `nuget.diphub.top`、SSH 默认连该域名的 root；换服务器时用 Variable `FEED_DOMAIN`、`NUGET_FEED_URL`
   或 Secret `FEED_SSH_HOST`、`FEED_SSH_USER`、`FEED_SSH_PORT` 覆盖。
4. Actions → Deploy NuGet feed → Run workflow（HTTPS 入口选 auto）。服务器已经装了 Caddy 时，流程只给它加一行
   `import /opt/dp-nuget/conf/Caddyfile`（先备份、校验不过自动还原）；没有 Caddy 且 80/443 空闲时用容器里的 Caddy；
   80/443 被 nginx 占用时选 nginx，按 `deploy/nuget-feed/nginx-site.conf.example` 自己配置。
   服务器连不上 Docker Hub 也没关系：镜像由 GitHub 拉好后经 SSH 传过去。重复运行即更新。
5. 之后每次合并到 main，CI 自动把包推到包源。

## 包状态网页

浏览器打开 `https://<域名>/`（自动跳到 `/status/`），输入包源的只读账号密码。页面按层级点进去，地址栏可以直接收藏：

- 首页 `#/`：包源地址、概览数字、每条产品线一张卡片、产品线之间的关系图、最近发布。
- 产品线 `#/line/<分类>`：点首页卡片进入。有结构导图（中间主体包，右边按类型分组的功能包，左边用到的其他产品线的包）、包列表、发布记录。
- 包 `#/pkg/<包名>`：说明、角色、小关系图、依赖（本包源里的包和 nuget.org 第三方包，按框架合并）、被哪些包依赖、可复制的 `PackageReference`、版本历史。
- 全部包 `#/packages` 和全部包依赖图 `#/graph`（分层图，默认去掉隔代连线）。

顶栏有“产品线”菜单和包搜索（按 `/` 聚焦）。关系图可以拖动平移、Ctrl+滚轮或右下角按钮缩放、全屏；鼠标移到方块上会高亮上下游，点方块进入对应页面。
结构导图里，依赖同产品线其他功能包的包挂在那个包后面（例如设备包挂在对应驱动后面）。

- 分类看包的标签 `dpcat-<分类>`（vision、inspection、motion、device、hmi、secs、workflow、ui），没有时按包名前缀判断。
- 主体包/功能包看标签 `dprole-<角色>`：core（主体包）、driver、device、backend、ui、runtime、tool，
  在各项目 csproj 里写 `<PackageTags>$(PackageTags);dprole-core</PackageTags>`；没有时按页面里的名单和包名规则判断。
- 包说明来自 csproj 的 `<Description>`，写清这个包做什么。
- 新仓库要新分类时改 `deploy/nuget-feed/status/index.html` 顶部的 `CATEGORIES`。

## 下游使用

下游仓库的 `NuGet.Config` 里登记包源 `dp`，第一次还原时输入账号密码：

- Visual Studio：第一次还原时会弹窗要求输入，勾选记住即可。
- 命令行（每台电脑一次）：
  `dotnet nuget add source https://<域名>/v3/index.json --name dp --username <用户名> --password <密码>`
  （写进用户级配置 `%AppData%\NuGet\NuGet.Config`，Windows 上密码加密保存，不会进仓库）
- 下游 CI：用仓库 Secrets 里的同一组账号密码在还原前执行上面的命令（Linux 上加 `--store-password-in-clear-text`）。
