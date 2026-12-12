## 1. 历史规格内容冲突

- [x] 1.1 Core 新增 `HistoricalSpecContentConflict`：统一定义内容冲突（验收或备注双方非空且归一后不同）与冲突保留去重规则。
- [x] 1.2 `MatchingCandidateProvider` 候选去重只合并内容一致或一方为空的记录，冲突版本全部保留。
- [x] 1.3 精确、规范化、近似快捷层检测同键冲突，强制人工并在候选列表中展示冲突版本。
- [x] 1.4 Embedding 召回 Top-K 中与最佳候选同规范化键且内容冲突时强制人工。
- [x] 1.5 应用层精确结果构造抽取为 `ExactMatchShortcutResultFactory`，预览与执行共用并支持冲突判定。

## 2. 决策门禁

- [x] 2.1 `EvaluatedCandidate` 增加强制人工原因；`DetermineDecision` 最先检查，任何模式不可覆盖。
- [x] 2.2 快捷层歧义写入强制人工原因，修复语义优先模式下歧义被绕过。
- [x] 2.3 近似规范化层在任何模式下遇阻断性警告均不确定性命中。

## 3. 前端默认配置

- [x] 3.1 `defaultMatchConfig` 改为 `enableLlmSemanticPriority: false`、`embeddingSemanticAutoApplyThreshold: 0`。
- [x] 3.2 前端默认配置测试覆盖上述两项。

## 4. 可读性

- [x] 4.0 `SemanticKernelMatchingService` 分部文件按职责重命名，并同步 `AiSensitiveLoggingContractTests` 中的文件路径。

## 5. 验证

- [x] 5.1 新增 `HistoricalConflictMatchingTests`（Core）与 `ExactMatchShortcutResultFactoryTests`（应用层）。
- [ ] 5.2 本地执行 `dotnet test AcceptanceSpecSystem.sln -c Debug -m:1` 全量通过（编写环境无 .NET SDK，需开发机执行）。
- [ ] 5.3 本地执行 `pnpm typecheck` 与 `pnpm test` 通过。
- [ ] 5.4 `openspec validate update-smart-fill-historical-conflict-gates --strict` 通过。
