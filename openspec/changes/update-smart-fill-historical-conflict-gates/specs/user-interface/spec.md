## ADDED Requirements

### Requirement: 智能填充默认匹配配置与后端规格一致
智能填充页面 SHALL 以与后端默认值和 `matching-engine` 规格一致的保守配置作为默认匹配配置：LLM 语义优先默认关闭，"高相似自动通过"阈值默认为 0（关闭）。用户 SHALL 仍可在匹配配置中手动开启这两项。

#### Scenario: 首次进入智能填充使用保守默认值
- **GIVEN** 用户首次进入智能填充页面或重置匹配配置
- **WHEN** 页面加载默认匹配配置
- **THEN** "LLM 语义优先"开关 SHALL 为关闭状态
- **AND** "高相似自动通过"阈值 SHALL 为 0

#### Scenario: 用户手动开启语义优先
- **GIVEN** 用户在匹配配置中开启"LLM 语义优先"并设置"高相似自动通过"阈值
- **WHEN** 用户发起匹配预览
- **THEN** 系统 SHALL 按用户设置提交匹配配置
