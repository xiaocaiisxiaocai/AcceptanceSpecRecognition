# Change: AI 运行状态失败分类、复检间隔拆分与低成本探测

## Why

`update-ai-readiness-refresh-and-failure-confirmation` 让可用服务不再反复退回"检测中"，但仍有三处不足：

- 业务调用的任何异常都计入"连续失败"。限流（429）、请求体过大或内容被拒（400/413/422）、单次超时说明的是这次请求，不是服务故障；两次这类失败就会把服务判为不可用，匹配会跳过它。
- 可用状态的复检间隔与不可用状态的重新探测共用 `StatusTtlSeconds`（30 秒）。可用服务每 30 秒做一次真实推理复检，对本地大模型占用明显。
- LLM 复检发送一次不限输出长度的对话，推理模型可能生成大量 token 才返回。

## What Changes

- 业务调用失败按类型处理：服务故障（5xx、401/403/404、连接/域名解析/TLS 失败、端点访问被拒）计入连续失败；请求侧拒绝（429 与其他 4xx）不改变状态；无法判断（超时、取消、未知异常）不计失败，只为已可用服务请求一次确认探测。
- Ollama 原生适配器失败时抛出带 HTTP 状态码的异常，以便分类。
- 新增 `AvailableRefreshSeconds`（默认 180 秒），用于可用状态的后台复检间隔；`StatusTtlSeconds`（默认 30 秒）仅用于不可用与检测中状态的过期。
- LLM 就绪探测限制输出为 1 个 token（OpenAI 兼容服务 `max_tokens=1`，Ollama `num_predict=1`）；服务以请求侧错误拒绝该限制时退回一次不限输出的探测。业务调用不受影响。

## Impact

- Affected specs: `ai-service-runtime`
- Affected code:
  - `Core/AI/SemanticKernel/AiServiceFailureClassifier.cs`、`AiServiceHttpException.cs`、`IAiServiceRuntimeStatusReporter.cs`
  - `Core/AI/SemanticKernel/OllamaNativeChatCompletionService.cs`、`OllamaNativeEmbeddingGenerator.cs`
  - `Core/Matching/Services/SemanticKernelEmbeddingService.cs`、`LlmMatchingAssistService.Generation.cs`
  - `Application/Services/AiServiceReadinessRegistry.cs`、`Application/Options/AiServiceReadinessOptions.cs`
  - `Api/Services/AiServiceReadinessProbeScheduler.cs`、`Api/ServiceCollectionExtensions.cs`
  - `appsettings.json`、`docker-compose.yml`、`.env.docker.example`、`docs/DEPLOY-WINDOWS-DOCKER.md`
- 不涉及数据库结构、API 路由或前端改动。
- 取舍：持续返回 429 的服务不会被判不可用；匹配仍会尝试它并由调用方报告请求失败。
