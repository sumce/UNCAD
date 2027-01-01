# 客户端与 UNCAD-Server 联合审计（#39）

> 审计日期：2026-12-15。性质：审计与验证，不改变授权协议、不修改线上数据、
> 不接触生产凭据。本报告区分**已证实行为**、**已证实风险/缺口**、**设计取舍**与
> **未验证项**；结论仅代表本次审计时点。

## 1. 基线与方法

| 侧 | 仓库 / commit | 说明 |
| --- | --- | --- |
| 客户端 | `sumce/UNCAD` `01f68ddcaf3e4c9d65b8b50f25baa294d24ec19c`（main） | 3.9.0.2 源码；PR #7（3.10.0 候选）未合并，不在本次审计范围 |
| 服务端 | `sumce/UNCAD-Server` `d46e79b`（main，2026-12-15 clone） | 只读克隆到 `D:\wt\server-src`；未改服务端代码 |
| 线上 | `https://uncad.aosa.me` 只读 GET | 仅 `/healthz`、`/api/releases/latest`；未探测 `/d/key/`（会写 ActivationLog） |

方法：

1. 逐段阅读客户端授权/登录/发布脚本与 UNCAD-Server 的授权、登录、发布、管理端实现。
2. 对照服务端仓库自带契约文档 [docs/CLIENT-CONTRACT.md](https://github.com/sumce/UNCAD-Server/blob/d46e79bad8fdf7722fca87f0c19aa4c1c13ad903/docs/CLIENT-CONTRACT.md)、[docs/API.md](https://github.com/sumce/UNCAD-Server/blob/d46e79bad8fdf7722fca87f0c19aa4c1c13ad903/docs/API.md)、
   [docs/DECISIONS-V2.md](https://github.com/sumce/UNCAD-Server/blob/d46e79bad8fdf7722fca87f0c19aa4c1c13ad903/docs/DECISIONS-V2.md)、`deploy/nginx.conf.example`。
3. 在本机运行测试（Windows x64）：
   - 服务端：`dotnet test UNCAD.Server.slnx` → **228/228 通过**（net10.0，0 失败/0 跳过，约 56s）。
   - 客户端相关：`OnlineLicenseMonitorTests`、`ClientLoginContractTests`、
     `ClientLoginWindowTests`、`SecurityHardeningTests` → **86/86 通过**（net48）。
4. 只读线上观测：`/healthz` 返回 `{"status":"ok",...}`；`/api/releases/latest` 返回
   `version=3.9.0.0`、`sha256=fcc00d13…67afd`、`sizeBytes=10449337`、
   `publishedUtc=2026-12-08T18:45:27`，经 CDN（`x-site-cache-status: DYNAMIC`），
   响应无 `Cache-Control` 头。

## 2. 结论摘要

- 授权链路的**核心契约一致**：客户端只接受 `https://uncad.aosa.me:443` 端点；
  只承认 `active` 才放行；v2 账号/设备/令牌与
  v1 授权码兼容路径均按契约返回 200 + 可解析文档；客户端侧 86 项、服务端 228 项测试通过。
- **未发现**可直接导致“未授权也能使用”或“授权文档被伪造”的已证实缺陷。
- 发现 **1 项文档/契约漂移**（影响运维预期与契约测试可信度）和 **数项加固缺口**
  （登录限速、CSRF/GET 副作用、同版本包覆盖、latest 缓存头、初始管理员口令日志），
  详见第 4 节。
- 客户端**没有自动更新/版本比较/下载校验**：更新发现与版本比较发生在官网与
  发布运维脚本，属于当前设计边界，不是本次发现的缺陷（第 5 节）。

## 3. 接口与语义核对

### 3.1 在线授权：v1 授权码与 v2 账号/设备

| 项 | 服务端实现 | 客户端实现 | 结论 |
| --- | --- | --- | --- |
| 路径 | `LicenseEndpoints`：`GET /d/key/{code}/pro.key`；`UNC-` 开头且非已存在账号 → v1，其余 → v2 | `OnlineLicenseMonitor.BuildEndpoint/BuildRequestUri` 拼 `{code}/pro.key`；v2 带 `device` 与 `X-Uncad-Token` | 一致 |
| v1 拒绝文档 | 200 + `Perpetual` + `ExpiresAt:null`，`status` ∈ `revoked/suspended/expired`；格式非法才 400 | `ParseResponse` 要求 200、可解析 JSON、`SchemaVersion=1`、`Product=="UNCAD Pro"`、`AuthorizationCode` 与请求码序数相等、`CustomerCode` 非空、非 Perpetual 必须有可解析到期时间；否则 `unavailable` | 一致（`ClientContractTests` 12 场景 + `RealHttpContractTests` 真 Kestrel） |
| v2 会话状态 | `AccountLicenseService.HeartbeatAsync` → `EvaluateAsync`：`device-missing` / `unknown` / `unbound` / `token-invalid` / `device-kicked` / `expired` / `suspended` / `revoked` / `active`；全部 HTTP 200 + 结构合法文档 | 非 `active` 一律立即停用；`device-kicked` 展示 `ActiveDeviceName`/`SignedInAt`；`token-invalid`/`unbound`/`device-missing` 提示重新登录 | 一致（`AccountSessionTests`、`DeviceBindingTests`、`RealHttpAccountSessionTests`） |
| 单设备在线 | 登录绑定设备时轮换令牌（旧令牌失效）、当前设备互踢；`Device.TokenHash` 只存 SHA-256 | 令牌 DPAPI 加密保存（`TokenCipher`），不存明文 | 一致（`TokenCipher_*`、`ReLoginRotatesToken_AndOldTokenBecomesInvalid`） |
| 端点守卫 | nginx `/d/key/` 不缓存、不重定向、不压缩/不改写 `Date`；HTTP 400 | `IsExpectedEndpoint`：https + `uncad.aosa.me` + 443；`AllowAutoRedirect=false`；8s 超时；响应体 ≤64KB；`Cache-Control: no-cache` | 一致 |
| 留痕 | `ActivationLog` 记录账号、设备、状态、IP、UA、客户端版本；写失败不影响下发；日志脱敏账号/设备 | 无 | 符合契约（`ActivationLogWriteFailure_*`、`RealHttp_ActivationLog_*`） |

### 3.2 WebView2 登录闭环

- 服务端 `ClientLoginEndpoints`：`/client/login` → `/client/authorize`（已登录才绑定设备、
  轮换令牌）→ `302 /client/callback?token&device&account&state`，回调页注入
  `window.__UNCAD_LICENSE__`。
- 客户端 `ClientLoginWindow`：一次性 128-bit `state` nonce、回调 host 必须是
  `https://uncad.aosa.me:443`、路径必须是 `/client/callback`、`state` 逐字符相等、
  `device` 必须等于本机设备 ID；账号优先取回调 `account`，缺失才回退同源
  `/api/account/profile`。上述均有测试覆盖（`ClientLoginContractTests` 等）。
- 旧客户端兼容：v1 授权码路径保留；v2 账号名禁止 `UNC-` 前缀并有 `AuthRoutingGuardTests`
  防止“`UNC-` 真实账号绕过设备校验”。

### 3.3 发布与版本

- 管理端：`/api/admin/*` 统一 `RequireAuthorization("AdminOnly")`（`AdminEndpoints.cs:44`）；
  `ReleaseEndpoints` 上传安装包 → 创建/更新 Release → 更新 `isLatest`（`ReleaseAdminService.UpdateAsync`
  在同一事务内降级其它版本）；`tools/publish-release.ps1` 执行“登录 → 上传 → 更新版本记录 →
  校验 `/api/releases/latest` 与公开下载字节/SHA”。
- 下载：`GET /api/releases/{version}/download` 公开、支持 Range；停用版本 403、缺失 404。
- 客户端**不检查更新、不比较版本、不自动下载**；更新由官网 `/api/releases/latest`
  展示 + 用户手工下载；`/api/releases/latest` 返回 `sha256`/`sizeBytes` 供核对。

## 4. 发现（已证实风险 / 缺口）

> 下列均由源码或只读观测证实；未在线上执行写入或攻击性验证。
> 均需在 UNCAD-Server 侧或运维侧另行处理，不改变本仓库授权协议与 fail-closed 策略。

| ID | 级别 | 发现 | 证据 | 建议 |
| --- | --- | --- | --- | --- |
| S-1 | **P1（文档/契约漂移）** | 服务端契约文档仍写“网络不可用 `unavailable`/`pending` 走 **30 分钟宽限**、**5 分钟**轮询”；当前客户端（3.9.0）**已取消离线宽限**：`RefreshInterval = 3 分钟`，`pending`/`unavailable` **立即停用**。`OnlineLicenseMonitorTests` 明确断言“不支持离线使用、无宽限”；服务端 `ClientContractValidator` 仍按旧客户端模型实现。 | 客户端 `OnlineLicenseMonitor.cs:75-80`、`ProductMetadata.cs:123-190`、`VersionChangeLog`（“取消离线宽限”）；服务端 [docs/CLIENT-CONTRACT.md](https://github.com/sumce/UNCAD-Server/blob/d46e79bad8fdf7722fca87f0c19aa4c1c13ad903/docs/CLIENT-CONTRACT.md) §1/§3/§8.7；测试 `RefreshInterval_IsThreeMinutes`、`PendingAndUnavailable_AreStoppedImmediately` | 更新 UNCAD-Server [CLIENT-CONTRACT.md](https://github.com/sumce/UNCAD-Server/blob/d46e79bad8fdf7722fca87f0c19aa4c1c13ad903/docs/CLIENT-CONTRACT.md) 与独立校验器，说明当前客户端无宽限；若维护者希望恢复宽限须新决策（客户端行为变更）。**不改变协议/字段**，旧客户端行为不受影响。 |
| S-2 | P2（加固缺口） | 登录/改密接口无速率限制、无锁定/退避；`/api/auth/login` 失败只记日志；服务端未注册 `AddRateLimiter/UseRateLimiter`。PBKDF2 与恒定时间假哈希已实现，**未发现**口令明文入库/入日志（审计字段 `PasswordHash` 记为 `***`）。 | `AccountEndpoints.cs:44-68`、`AccountService.cs:70-106`、`Program.cs`（无 RateLimiter）；`AccountEndpoints.cs:149-160` | 在 nginx 或服务端对 `/api/auth/*` 增加限速/退避（**不要**对 `/d/key/` 限速：429 会被客户端当作网络故障；nginx 注释已说明）；对管理员登录增加告警。 |
| S-3 | P2（加固/设计风险） | 已注册 `AddAntiforgery()` 但全仓无 `ValidateAntiforgery`/CSRF 头校验；Cookie `SameSite=Lax`。`GET /client/authorize` 是**有副作用的 GET**（绑定设备、轮换令牌、踢掉当前设备），顶层导航可携带 Cookie 触发；回调 URL 携带一次性 `token`（会进入浏览器历史/可能被日志/ Referer 记录）。 | `Program.cs:76`；`ClientLoginEndpoints.cs:38-71`；`AccountService.cs:30-37` | 将设备绑定/换令牌改为 POST + 一次性服务端 nonce（或校验 `state` 由服务端签发）；令牌改放 fragment 或短时一次性 code；至少降低顶层 GET 的 CSRF 与 token 暴露面。`/client/authorize` 需要登录 + state 与插件匹配，目前未发现可直接窃取令牌的路径，故列为加固项而非已证实漏洞。 |
| S-4 | P2（发布追溯） | 服务端允许**同版本覆盖**安装包：`SaveAsync` 临时文件 `File.Move(overwrite: true)`；`PUT /api/admin/releases/{version}/package` 不校验旧包/哈希；上传文件先落盘、后写 DB（无事务），审计写入失败会返回 500 但包已存在；`/api/account/releases` 的 `sha256` 取数据库值，可能与磁盘实际不一致（`/api/releases/latest` 与 admin `packages` 取磁盘值）。 | `ReleasePackageStorage.cs:93-142`；`ReleaseEndpoints.cs:119-175`；`ReleaseAdminService.cs:103-165` | 服务端拒绝“同版本不同 SHA”的无记录覆盖（要求显式 force + 变更记录，或禁止覆盖）；把上传/记录/审计纳入可重试且幂等的流程；`account/releases` 与 `latest` 统一以磁盘实际哈希为准或校验一致性。本仓库 #36 的 manifest/校验可先挡住“版本/commit/哈希不匹配”的误发布，但不能替代服务端保护。 |
| S-5 | P3（设计取舍/缓存） | `/api/releases/latest` 只从**本机托管的安装包**中挑选，忽略 `Release.DownloadUrl` 外部地址：历史上“仅填外部 URL”的版本不会成为 latest（发布页以托管包为准，契约已变）。`/api/releases/latest` 与下载响应未显式 `Cache-Control: no-store`；线上当前 CDN 为 `DYNAMIC`，但未来若开启缓存可能让 latest/下载出现旧内容。 | `ReleaseEndpoints.cs:37-91`；线上响应头无 `Cache-Control`；`deploy/nginx.conf.example` 只对 `/d/key/` 明确关缓存 | 在 `latest`/下载响应加 `Cache-Control: no-store`（或 CDN 排除规则）；在文档说明外部 URL 版本不再参与 latest；如需外部 URL 版本，另开决策。 |
| S-6 | P3（运维） | 未设置 `UNCAD_ADMIN_PASSWORD`、且库中尚无管理员时，启动会生成一次性随机口令并**以明文写日志**（`DatabaseBootstrap`）。生产部署文档要求用环境变量传入口令；若遗漏该变量，日志查看者/聚合系统可见初始管理员口令。 | `DatabaseBootstrap.cs:164-200`；`deploy/docker-compose*.yml` | 部署检查强制 `UNCAD_ADMIN_PASSWORD`；或改为仅在控制台输出/写入仅管理员可读的文件，避免日志聚合保留明文；首次登录强制改密。 |
| S-7 | P3（发布半状态） | `publish-release.ps1` 由多次 API 调用组成：上传（新版本立即 `IsEnabled=true`）→ 更新 `isLatest`/notes → 校验 latest 与下载。step 3 失败会留下“已上传、已启用但非最新”的版本；step 4 校验失败时 latest 已切换但脚本报错退出；均无自动回滚。 | `tools/publish-release.ps1` 四步流程；`ReleaseEndpoints`/`ReleaseAdminService` | 保持“重跑即恢复”的幂等语义并在 runbook 记录半状态处置；#36 manifest/预检可把版本/哈希/证据校验前移；长期可增加“发布记录 → 单次 promote”接口（服务端）。 |

> 说明：S-1 是本次唯一与“当前客户端行为”直接冲突的已证实项，且是**文档/契约测试**问题，
> 不是授权失效。S-2/S-3/S-6 属安全加固；S-4/S-5/S-7 属发布可靠性与追溯。

## 5. 设计边界与未验证项

设计边界（非缺陷）：

- **无客户端自动更新**：更新 = 官网/个人中心下载新包；版本比较与发布门禁在
  `release.ps1`/`Bump-Version.ps1` 与发布运维流程；客户端不进行版本比较或下载哈希校验，
  仅 `/api/releases/latest` 提供哈希供人工/发布脚本核对。若需要自动更新，应新立决策与任务。
- **无离线宽限**：当前客户端要求服务器明确 `active`；网络失败/`pending`/`unavailable`
  立即停用（用户既有决策）。与 S-1 的文档差异见上。
- **v2 单设备在线**：同一账号同时只允许一台在线设备，新登录令牌轮换并踢掉旧设备；
  被踢设备不能凭旧令牌恢复，需重新登录（契约测试覆盖）。
- **数据回传域已删除**：`/api/client/submissions*` 等写路由返回 404/405（服务端
  `MachineLedgerTests` 类回归；本次未运行该仓库全部历史测试以外的额外验证，228 项已包含）。

未验证 / 本轮不能声称：

- 未在真实 AutoCAD 2022 WebView2 中交互走完登录闭环（仅客户端单元/契约测试与源码核对）。
- 未对线上 `/d/key/` 发起请求（避免写生产 ActivationLog），未验证线上服务器当前部署版本
  是否与 `d46e79b` 完全一致（仅能确认 `/api/releases/latest` 与 `/healthz` 行为）。
- 未做服务端漏洞扫描、依赖 CVE 扫描、压力/限流测试、数据库导出/审计日志保留策略核查。
- 未验证 CDN 控制台当前缓存规则（仅依据响应头与 nginx 样例）。
- 未审计 UNCAD-Server 的 SMTP/公告/公司后台等全部功能（仅在授权、发布、登录、管理端
  权限边界内抽查）；`AdminLicenseLifecycleTests` 覆盖公司授权生命周期。

## 6. 建议对 UNCAD-Server 提交的后续项（独立仓库）

1. **S-1**：同步 [docs/CLIENT-CONTRACT.md](https://github.com/sumce/UNCAD-Server/blob/d46e79bad8fdf7722fca87f0c19aa4c1c13ad903/docs/CLIENT-CONTRACT.md)（轮询 3 分钟、无离线宽限）与独立契约校验器；
   补一条“无宽限”的契约断言。
2. **S-2**：`/api/auth/*` 限速/退避（nginx 或应用层）。
3. **S-3**：设备绑定/换令牌改 POST + 服务端一次性 state；令牌避免置于可留存的回调 URL。
4. **S-4**：同版本包覆盖保护与磁盘/数据库哈希一致性；上传事务化/幂等。
5. **S-5/S-6**：`latest`/下载 `no-store`；初始管理员口令不入日志聚合。
6. 服务端 3.0 大改与客户端 3.9.0 的兼容性：协议字段未变，v1/v2 兼容路径测试通过，
   但**发布页/更新说明**需与客户端版本同步（`PROJECT_CONTEXT` 与站点 latest 由发布门禁维护）。

上述各项若涉及协议/行为变更，须先在 UNCAD-Server 建立决策与回归；本仓库不改变授权协议。

## 7. 结论与关闭依据

本次联合审计完成：双方基线 commit 固定；接口/字段/状态码/错误语义、身份与授权边界、
过期/断网语义、更新与发布链路、密钥与日志脱敏均已核对；正常授权、授权失败/过期、
网络异常、版本不兼容（旧客户端 v1 兼容）、下载一致性、发布切换失败均有代码路径与
测试/只读观测依据。未发现已证实的授权绕过；S-1 需服务端文档/契约测试同步，S-2..S-7
为加固与发布可靠性建议，已在 UNCAD-Server 另立跟进项（如维护者要求可合并为一个跟踪 Issue）。
本报告不改变客户端与服务器协议，不改变 fail-closed 策略。
