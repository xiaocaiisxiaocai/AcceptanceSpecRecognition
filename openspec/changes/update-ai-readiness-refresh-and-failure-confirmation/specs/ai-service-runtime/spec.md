## ADDED Requirements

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
