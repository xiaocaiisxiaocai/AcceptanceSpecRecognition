## ADDED Requirements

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
