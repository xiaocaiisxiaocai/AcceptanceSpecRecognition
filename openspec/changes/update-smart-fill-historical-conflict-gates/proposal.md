# Change: 历史规格内容冲突转人工，并让智能填充默认匹配配置回到规格约定

## Why

2026-12-11 代码审查确认了三类会在无人复核时直接填错的路径：

1. **历史内容冲突被静默取一条**：同一"项目+规格"在库中存在验收/备注内容不一致的多条记录（典型：未按机型过滤时不同机型的同名规格、重复导入后人工修订），候选去重按"内容更完整、更新"只保留一条；规范化层把 `7.5kW`/`7500W` 等写法归为同一键后，项目+规格模式下也从不判歧义，直接取排序第一条自动采用。审核员看不到另一条历史值。
2. **快捷层歧义在语义优先模式下被绕过**：精确/规范化/近似快捷层会写入确定性 `Equivalent` 结论，`DetermineDecision` 在语义优先模式下先于歧义判断返回自动采用，导致"仅规格模式同规格多条候选"等本应人工确认的行被自动采用。
3. **前端默认配置偏离规格**：`matching-engine` 规格约定 `EnableLlmSemanticPriority` 默认关闭，后端默认 `EmbeddingSemanticAutoApplyThreshold = 0`（关闭）；但智能填充前端默认开启语义优先并把"高相似自动通过"设为 0.9，使 LLM 仅返回 `uncertain` 的行也会被自动采用，`HighConfidenceThreshold = 0.95` 门禁被实际绕过。近似规范化层在语义优先模式下还会跳过未识别单位/品牌/格式警告直接确定性命中。

## What Changes

- 候选准备阶段 SHALL 只合并内容一致（或一方为空）的重复记录，内容冲突的历史版本全部保留为候选。
- 精确、规范化、近似三个快捷层以及 Embedding 召回 Top-K 中，当同一匹配键下存在验收或备注内容冲突的候选时，SHALL 判为"历史规格内容冲突"，强制人工确认，并在候选列表中展示冲突版本。
- 快捷层判出的歧义与历史冲突 SHALL 作为强制人工条件，任何模式（含语义优先）都不得被 LLM 或确定性等价结论覆盖。
- 应用层"仅精确匹配 / 全部精确命中"路径与预览、执行共用同一结果构造器，保证预览与执行一致。
- **BREAKING（默认行为）**：智能填充前端默认 `enableLlmSemanticPriority = false`、`embeddingSemanticAutoApplyThreshold = 0`，与后端默认值及规格一致；用户仍可在匹配配置中手动开启。
- 近似规范化层在任何模式下遇到未识别单位/品牌/格式等阻断性警告时 SHALL 不做确定性命中，改由后续 Embedding/LLM 流程处理。

- 匹配服务分部文件按职责重命名（纯重命名，不改逻辑）：`Shortcuts`→`DeterministicLayers`、`Embedding`→`BatchPipeline`、`Candidates`→`CandidateSelection`、`Llm`→`LlmAdjudication`、`Results`→`ScoringAndResults`、`Types`→`InternalTypes`。

不在本变更范围：默认配置改由后端接口下发、LLM 置信度校准、打分口径重构（另行提案）。

## Impact

- Affected specs: `matching-engine`、`user-interface`
- Affected code:
  - `src/AcceptanceSpecSystem.Core/Matching/Services/HistoricalSpecContentConflict.cs`（新增）
  - `src/AcceptanceSpecSystem.Core/Matching/Services/SemanticKernelMatchingService.{DeterministicLayers,CandidateSelection,Decisions,InternalTypes,ManualReviewGuards}.cs`
  - `src/AcceptanceSpecSystem.Application/Services/MatchingCandidateProvider.cs`
  - `src/AcceptanceSpecSystem.Application/Services/ExactMatchShortcutResultFactory.cs`（新增）
  - `src/AcceptanceSpecSystem.Application/Services/MatchingPreviewAppService.cs`、`MatchingWorkflowSupportService.Matching.cs`
  - `web/src/api/matching.ts`
- 用户可感知影响：默认配置下自动采用率会下降、人工确认行增多；换取误填风险下降。
