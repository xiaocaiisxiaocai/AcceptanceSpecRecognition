# ai-service-runtime Specification

## Purpose
TBD - created by archiving change tune-ai-readiness-failure-classification-and-probe-cost. Update Purpose after archive.
## Requirements
### Requirement: 业务调用失败分类

系统 SHALL 按失败类型处理 LLM/Embedding 业务调用失败：服务故障 SHALL 计入连续失败；请求侧拒绝 SHALL NOT 改变运行状态；无法判断的失败 SHALL NOT 计入连续失败，仅对已可用的服务用途请求一次确认探测。

#### Scenario: 服务故障

- **GIVEN** 某服务的 Embedding 用途已确认可用
- **WHEN** 一次业务调用返回 5xx、401、403、404，或连接、域名解析、TLS 握手失败
- **THEN** 系统将其计为一次失败并按连续失败规则处理

#### Scenario: 请求侧拒绝

- **GIVEN** 某服务的 LLM 用途已确认可用
- **WHEN** 一次业务调用返回 429 或其他 4xx（401、403、404、408 除外）
- **THEN** 系统不改变该服务用途的运行状态与失败计数

#### Scenario: 无法判断的失败

- **GIVEN** 某服务的 LLM 用途已确认可用
- **WHEN** 一次业务调用超时或抛出无法归类的异常
- **THEN** 系统不增加失败计数
- **AND** 系统标记待确认并发起一次确认探测

### Requirement: 可用复检间隔独立配置

系统 SHALL 使用 `AiServiceReadiness:AvailableRefreshSeconds`（默认 180 秒）决定可用状态的后台复检间隔，并 SHALL 使用 `AiServiceReadiness:StatusTtlSeconds`（默认 30 秒）决定不可用与检测中状态的过期时间；两个值 SHALL 大于 0。

#### Scenario: 不可用状态先于可用状态到期

- **GIVEN** `StatusTtlSeconds` 为 30、`AvailableRefreshSeconds` 为 180
- **AND** 服务 A 可用、服务 B 不可用
- **WHEN** 经过 31 秒
- **THEN** 服务 B 可重新探测
- **AND** 服务 A 仍为可用且尚未到复检时间

### Requirement: 低成本 LLM 就绪探测

系统 SHALL 在 LLM 就绪探测与复检中将输出限制为 1 个 token；当服务以请求侧错误拒绝该限制时，系统 SHALL 退回一次不限输出的探测。业务调用 SHALL NOT 受此限制影响。

#### Scenario: 探测限制输出

- **WHEN** 系统对 LLM 用途发起就绪探测
- **THEN** 请求携带最大输出 1 个 token（Ollama 原生接口为 `num_predict=1`）

#### Scenario: 服务拒绝输出上限

- **GIVEN** 服务对带输出上限的请求返回 400
- **WHEN** 系统发起 LLM 就绪探测
- **THEN** 系统退回一次不带输出上限的探测
- **AND** 该探测成功时报告 available

### Requirement: 可用状态到期后台复检

系统 SHALL 在 AI 服务某用途经真实调用确认可用后持续报告其为 available，直至复检或真实调用连续失败；状态超过可用复检间隔（`AvailableRefreshSeconds`）时系统 SHALL 在查询时返回 available 并在后台登记至多一个复检，不得因到期而向查询方返回 checking。

#### Scenario: 可用状态到期后查询

- **GIVEN** 某服务的 Embedding 用途已确认可用
- **AND** 距最近一次成功已超过 `AvailableRefreshSeconds`
- **WHEN** 客户端多次查询 `/api/ai-services/selection?purpose=embedding`
- **THEN** 每次均返回 `available`
- **AND** 系统仅登记一次后台复检

#### Scenario: 复检成功

- **GIVEN** 后台复检正在进行
- **WHEN** 复检的最小真实调用成功
- **THEN** 系统刷新最近成功时间并结束本次复检登记

#### Scenario: 复检登记失效

- **GIVEN** 复检登记后超过检测 TTL 仍未回写结果
- **WHEN** 再次查询该服务用途
- **THEN** 系统允许登记新的复检

### Requirement: 可用服务失败需连续确认

系统 SHALL 对曾确认可用的服务用途在首次失败时保持 available 并标记待确认，并 SHALL 立即发起一次确认探测；仅当连续两次失败时才报告为 unavailable。尚未确认可用的服务用途失败时系统 SHALL 立即报告 unavailable。

#### Scenario: 单次失败后确认成功

- **GIVEN** 某服务的 LLM 用途已确认可用
- **WHEN** 一次真实调用或复检失败
- **THEN** 系统仍报告 available 且匹配可继续尝试该服务
- **AND** 系统立即发起一次确认探测
- **AND** 确认探测成功后失败计数清零

#### Scenario: 连续两次失败

- **GIVEN** 某服务用途已因首次失败处于待确认
- **WHEN** 确认探测或下一次真实调用再次失败
- **THEN** 系统报告该服务用途为 unavailable
- **AND** 系统不再自动排队重试，待不可用状态过期后由查询重新探测

#### Scenario: 未确认可用的服务失败

- **GIVEN** 某服务用途从未确认可用
- **WHEN** 首次探测失败
- **THEN** 系统立即报告 unavailable

#### Scenario: 配置变更

- **GIVEN** 某服务存在可用状态、失败计数或复检登记
- **WHEN** 该服务配置被修改
- **THEN** 系统清除其全部运行状态、失败计数与复检登记，并忽略旧代次的探测结果

### Requirement: Ollama 请求驻留策略一致

系统 SHALL 为 Ollama Chat 与 Embedding 请求使用同一个可配置的模型驻留策略，并 SHALL 允许部署将模型配置为永久驻留或有限时长驻留。

#### Scenario: Chat 与 Embedding 使用统一驻留值

- **GIVEN** 应用配置了 Ollama 驻留值
- **WHEN** 系统分别发送 Chat 与 Embedding 原生请求
- **THEN** 两类请求体均携带该驻留值
- **AND** 不再由 Chat 单独写死为 30 分钟

#### Scenario: 非 Ollama 服务不受影响

- **GIVEN** AI 服务类型为 OpenAI、Azure OpenAI、LM Studio 或其他 OpenAI 兼容服务
- **WHEN** 系统创建 Chat 或 Embedding 客户端
- **THEN** 系统继续使用该服务原有的连接器与超时语义

### Requirement: Ollama Embedding 使用原生运行时

系统 SHALL 通过 Ollama 原生 Embedding API 生成向量，并 SHALL 保持批量输入、调用取消与结果顺序。

#### Scenario: 批量输入返回等量向量

- **GIVEN** 系统向 Ollama 提交多条 Embedding 输入
- **WHEN** Ollama 成功返回向量
- **THEN** 系统按输入顺序返回相同数量的向量
- **AND** 每个向量保留远端返回的维度

#### Scenario: 返回数量不一致

- **GIVEN** Ollama 返回的向量数量与输入数量不一致
- **WHEN** 系统解析响应
- **THEN** 系统将本次调用视为失败
- **AND** 不向业务层返回错位向量

### Requirement: AI 就绪状态基于真实调用

系统 SHALL 仅在目标模型存在且完成对应用途的最小真实调用后，将 Ollama 服务报告为 available。

#### Scenario: 模型存在但 runner 无法完成调用

- **GIVEN** `/api/tags` 中存在已配置模型
- **AND** 模型加载、Chat 或 Embedding 调用失败或超时
- **WHEN** readiness 执行探测
- **THEN** 系统不得将该服务报告为 available
- **AND** 系统记录不包含输入、回复正文、向量或 ApiKey 的失败日志

#### Scenario: 真实调用成功

- **GIVEN** 已配置模型存在
- **WHEN** LLM 完成最小对话或 Embedding 返回非空向量
- **THEN** 系统将对应服务用途报告为 available

### Requirement: 应用启动后台预热

系统 SHALL 支持在应用启动后后台触发已启用优先 AI 服务的预热，并 SHALL 保证预热失败不阻断 HTTP 服务启动。

#### Scenario: 启用启动预热

- **GIVEN** 启动预热配置为启用
- **WHEN** 应用主机启动
- **THEN** 系统分别请求 LLM 与 Embedding 优先配置的 readiness 探测
- **AND** 复用既有 single-flight、并发上限与状态上报

#### Scenario: 预热失败

- **GIVEN** 远端 Ollama 不可用或模型加载超时
- **WHEN** 启动预热执行
- **THEN** API 进程继续启动并提供非 AI 功能
- **AND** 对应 AI 服务状态为 unavailable 或待后续重试

### Requirement: Ollama 运行时日志保护业务内容

系统 SHALL 记录模型加载与推理耗时等运行指标，并 SHALL 避免记录业务输入、模型回复正文、Embedding 数据和凭据。

#### Scenario: 记录成功调用指标

- **WHEN** Ollama Chat 或 Embedding 调用成功
- **THEN** 日志可包含服务标识、模型、总耗时、加载耗时与 token 计数
- **AND** 日志不包含提示词、回复正文、向量或 ApiKey

