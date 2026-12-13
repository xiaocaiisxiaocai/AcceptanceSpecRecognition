# Change: 收紧匹配自动放行闸门

## Why

全量审查发现数处匹配闸门会在 LLM 故障、候选歧义、流式复核或多型号场景下错误放行自动填充，验收场景中错填物料是最危险的错误。

## What Changes

- LLM 熔断后未实际裁决的行，不得仅凭高 Embedding 分自动填充，一律转人工
- 语义优先模式下，歧义行即使 LLM 判等价也转人工
- 流式 LLM 复核对服务端重算结果带硬冲突的行，不再签发自动填充许可
- 源项与候选含多个型号时，一个一致、另一个不同同样判型号冲突
- LLM 返回的置信度按百分数（10~100）规整，避免被钳成 1.0
- 数值提取区分千分位逗号（1,000 = 1000）与小数逗号（0,5 = 0.5）

## Impact

- Affected specs: `matching-engine`
- Affected code: `Core/Matching/Services/`、`Application/Services/MatchingWorkflowSupportService.LlmReview.cs`
