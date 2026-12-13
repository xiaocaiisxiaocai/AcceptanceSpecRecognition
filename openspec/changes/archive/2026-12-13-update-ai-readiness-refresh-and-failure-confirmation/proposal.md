# Change: 可用 AI 服务后台复检与失败确认

## Why

运行状态注册表对所有状态统一使用 `StatusTtlSeconds`（默认 30 秒）过期。已确认可用的 LLM/Embedding 服务只要 30 秒内没有真实调用，下一次查询就会退回 `checking` 并同步触发一次真实探测；前端在切换页面、开始识别/匹配/语义搜索时因此反复显示"正在检测 LLM/Embedding 服务可用性"，表现为 AI 服务"一直重连"。

此外，业务调用或探测只要失败一次，曾可用的服务就会被判为 `unavailable` 30 秒，期间匹配选择器（`CanAttempt`）会直接跳过该服务，界面也在不可用、检测中、可用之间跳动。

## What Changes

- 已确认可用的服务状态不再随时间过期；超过 `StatusTtlSeconds` 仅标记"到期待复检"，查询继续返回 `available` 并在后台登记一次复检（同一服务/用途 single-flight，复检登记超过检测 TTL 未回写视为失效）。
- 曾可用的服务首次失败（真实调用或复检）保持 `available` 并标记待确认，探测器立即排一次确认探测；连续两次失败才判为 `unavailable`，任何一次成功清零失败计数。
- 从未确认可用的服务（未知/检测中）失败仍立即判为 `unavailable`；`unavailable` 与 `checking` 状态仍按 TTL 过期后重新探测；配置变更仍使全部状态、失败计数与复检登记立即失效。
- 本变更细化 `harden-ollama-runtime-readiness` 中"模型存在但 runner 无法完成调用"场景：该场景适用于尚未确认可用或确认探测同样失败的服务；"仅在真实调用成功后报告 available"保持不变。

## Impact

- Affected specs: `ai-service-runtime`
- Affected code:
  - `AcceptanceSpecSystem.Application/Services/AiServiceReadinessRegistry.cs`
  - `AcceptanceSpecSystem.Application/Services/AiServiceSelectionAppService.cs`
  - `AcceptanceSpecSystem.Api/Services/AiServiceReadinessProbeScheduler.cs`
  - API readiness 相关测试
- 不涉及数据库结构、API 路由、响应字段或前端改动；`/api/ai-services/selection` 的 `checkedAt` 表示最近一次成功时间。
- 取舍：服务长时间无人使用期间若真实宕机，首次查询仍显示可用，直至复检或真实调用连续两次失败后改判。
