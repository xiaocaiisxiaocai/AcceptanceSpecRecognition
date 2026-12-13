## ADDED Requirements

### Requirement: 自动填充放行闸门

系统 SHALL 只在存在可信依据且无硬冲突时自动放行；LLM 未实际裁决、候选歧义、硬冲突或型号冲突的行一律转人工确认。

#### Scenario: LLM 熔断后的强 Embedding 行
- **GIVEN** LLM 连续失败触发熔断
- **WHEN** 后续行 Embedding 分很高但未经 LLM 裁决
- **THEN** 该行转人工确认，不自动填充

#### Scenario: 歧义行不走语义优先
- **GIVEN** 启用语义优先模式且 Top-1 与 Top-2 分差过小
- **WHEN** LLM 判定等价
- **THEN** 该行转人工确认

#### Scenario: 流式复核遇硬冲突
- **GIVEN** 服务端重算的最佳匹配含硬冲突
- **WHEN** LLM 流式复核给出高分
- **THEN** 决定为人工确认，不签发自动填充许可

#### Scenario: 多型号部分不一致
- **GIVEN** 源项与候选各含两个型号，一个相同、一个不同
- **WHEN** 生成匹配证据
- **THEN** 产生型号冲突问题并转人工确认
