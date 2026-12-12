using System.Collections.Concurrent;
using static AcceptanceSpecSystem.Application.Services.MatchingResultHelpers;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using AcceptanceSpecSystem.Core.AI.SemanticKernel;
using AcceptanceSpecSystem.Core.Documents.Models;
using AcceptanceSpecSystem.Core.Matching.Interfaces;
using AcceptanceSpecSystem.Core.Matching.Models;
using AcceptanceSpecSystem.Core.TextProcessing.Interfaces;
using AcceptanceSpecSystem.Data.Entities;
using AcceptanceSpecSystem.Data.Repositories;

namespace AcceptanceSpecSystem.Application.Services;

public sealed partial class MatchingWorkflowSupportService
{
    private async Task<MatchingConfig> ResolveExecutionMatchingConfigAsync(MatchConfigDto? dto)
    {
        return await _matchingConfigResolver.ResolveAsync(dto);
    }

    private static Dictionary<int, ExecutionMatchSnapshot> BuildExecutionPreviewSnapshots(
        IReadOnlyCollection<ExecutionHistoryPreviewTableSnapshot>? previewTables)
    {
        if (previewTables == null || previewTables.Count == 0)
        {
            return [];
        }

        return previewTables.ToDictionary(
            table => table.TableIndex,
            table =>
            {
                var sourceRowLookup = table.Items
                    .GroupBy(item => item.RowIndex)
                    .ToDictionary(
                        group => group.Key,
                        group =>
                        {
                            var item = group.First();
                            return new MatchSourceItem
                            {
                                RegionId = item.RegionId,
                                RegionIndex = item.RegionIndex,
                                AcceptanceColumnIndex = item.AcceptanceColumnIndex,
                                RemarkColumnIndex = item.RemarkColumnIndex,
                                RowIndex = item.RowIndex,
                                Project = item.SourceProject,
                                Specification = item.SourceSpecification
                            };
                        });

                var matchLookup = table.Items
                    .Where(item => item.BestMatch != null)
                    .GroupBy(item => item.RowIndex)
                    .ToDictionary(
                        group => group.Key,
                        group => ConvertPreviewBestMatchToMatchResult(group.First().BestMatch!));

                return new ExecutionMatchSnapshot
                {
                    MatchLookup = matchLookup,
                    SourceRowLookup = sourceRowLookup
                };
            });
    }

    private static bool ExecutionPreviewSnapshotCoversMappings(
        BatchTableFillMapping table,
        ExecutionMatchSnapshot? snapshot,
        MatchingApprovalTokenService.ApprovalTokenBundle? reviewApprovalBundle)
    {
        if (snapshot == null)
        {
            return false;
        }

        foreach (var mapping in table.Mappings)
        {
            if (mapping.SpecId.GetValueOrDefault() <= 0)
            {
                if (!snapshot.SourceRowLookup.ContainsKey(mapping.RowIndex))
                {
                    return false;
                }
                continue;
            }

            // previewTables 来自客户端回传，只能作为性能快照，不能单独决定规格是否可执行。
            // 无服务端签名 token 的规格映射必须重建当前匹配门禁，避免客户端伪造 autoApply。
            return false;
        }

        return true;
    }

    private static HashSet<int> GetRowsRequiringCurrentMatch(
        BatchTableFillMapping table,
        MatchingApprovalTokenService.ApprovalTokenBundle? reviewApprovalBundle)
    {
        return table.Mappings
            .Where(mapping => mapping.SpecId.GetValueOrDefault() > 0)
            .Select(mapping => mapping.RowIndex)
            .ToHashSet();
    }

    private static bool MissingSourceRowsForTokenValidation(
        BatchTableFillMapping table,
        ExecutionMatchSnapshot? snapshot,
        MatchingApprovalTokenService.ApprovalTokenBundle? reviewApprovalBundle)
    {
        if (reviewApprovalBundle == null)
        {
            return false;
        }

        return table.Mappings.Any(mapping =>
            MappingHasApprovalToken(table.TableIndex, mapping, reviewApprovalBundle) &&
            snapshot?.SourceRowLookup.ContainsKey(mapping.RowIndex) != true);
    }

    private static bool MappingHasApprovalToken(
        int tableIndex,
        FillMapping mapping,
        MatchingApprovalTokenService.ApprovalTokenBundle? reviewApprovalBundle)
    {
        return reviewApprovalBundle?.Tokens.ContainsKey(
            new MatchingApprovalTokenService.ApprovalLookupKey(tableIndex, mapping.RowIndex)) == true;
    }

    private static MatchResult ConvertPreviewBestMatchToMatchResult(MatchResultDto dto)
    {
        return new MatchResult
        {
            SourceText = string.Empty,
            MatchedText = $"{dto.Project} {dto.Specification}".Trim(),
            MatchedSpecId = dto.SpecId,
            MatchedProject = dto.Project,
            MatchedSpecification = dto.Specification,
            MatchedAcceptance = dto.Acceptance,
            MatchedRemark = dto.Remark,
            Score = dto.Score,
            EmbeddingScore = dto.EmbeddingScore,
            ScoreDetails = new Dictionary<string, double>(dto.ScoreDetails),
            Decision = ParseMatchDecision(dto.Decision),
            IsAmbiguous = dto.IsAmbiguous,
            ScoreGap = dto.ScoreGap,
            RerankSummary = dto.RerankSummary,
            LlmEquivalence = ConvertPreviewLlmEquivalence(dto.LlmEquivalence)
        };
    }

    private static MatchDecision ParseMatchDecision(string? value)
    {
        return value switch
        {
            "autoApply" => MatchDecision.AutoApply,
            "reject" => MatchDecision.Reject,
            _ => MatchDecision.ManualReview
        };
    }

    private static LlmEquivalenceAdjudicationResult? ConvertPreviewLlmEquivalence(LlmEquivalenceDto? dto)
    {
        if (dto == null)
        {
            return null;
        }

        return new LlmEquivalenceAdjudicationResult
        {
            Verdict = ParseLlmEquivalenceVerdict(dto.Verdict),
            ReasonType = ParseLlmEquivalenceReasonType(dto.ReasonType),
            Confidence = dto.Confidence,
            Reason = dto.Reason
        };
    }

    private static LlmEquivalenceVerdict ParseLlmEquivalenceVerdict(string? value)
    {
        return value switch
        {
            "equivalent" => LlmEquivalenceVerdict.Equivalent,
            "different" => LlmEquivalenceVerdict.Different,
            _ => LlmEquivalenceVerdict.Uncertain
        };
    }

    private static LlmEquivalenceReasonType ParseLlmEquivalenceReasonType(string? value)
    {
        return value switch
        {
            "format_only" => LlmEquivalenceReasonType.FormatOnly,
            "punctuation_only" => LlmEquivalenceReasonType.PunctuationOnly,
            "equivalent_expression" => LlmEquivalenceReasonType.EquivalentExpression,
            "symbol_equivalent" => LlmEquivalenceReasonType.SymbolEquivalent,
            "semantic_difference" => LlmEquivalenceReasonType.SemanticDifference,
            "symbol_conflict" => LlmEquivalenceReasonType.SymbolConflict,
            _ => LlmEquivalenceReasonType.Uncertain
        };
    }

    /// <summary>
    /// 执行前重建服务端匹配快照。客户端预览只负责交互展示；即使携带审批 token，
    /// 执行审计证据也必须由服务端当前匹配结果生成，避免伪造分数、候选和 LLM 说明。
    /// </summary>
    private async Task<ExecutionMatchSnapshot> BuildCurrentMatchLookupAsync(
        WordFile wordFile,
        int tableIndex,
        int? projectColumnIndex,
        int? specificationColumnIndex,
        int? headerRowStart,
        int? headerRowCount,
        int? dataStartRow,
        int? dataEndRow,
        IReadOnlyList<BatchTableRegionConfig>? regions,
        bool filterEmptySourceRows,
        int? customerId,
        int? processId,
        int? machineModelId,
        MatchingConfig config,
        DataScopeResult scope,
        ExecutionMatchSnapshot? existingSnapshot = null,
        IReadOnlySet<int>? rowIndexesRequiringCurrentMatch = null,
        CancellationToken cancellationToken = default)
    {
        if (!projectColumnIndex.HasValue || !specificationColumnIndex.HasValue)
        {
            return new ExecutionMatchSnapshot();
        }

        var sourceRows = await ExtractMatchSourceItemsForRegionsAsync(
            wordFile,
            tableIndex,
            projectColumnIndex.Value,
            specificationColumnIndex.Value,
            headerRowStart,
            headerRowCount,
            dataStartRow,
            dataEndRow,
            regions,
            filterEmptySourceRows,
            cancellationToken);

        if (sourceRows.Count == 0)
        {
            throw Failure(400, "无法重建执行前的源项目/规格数据，请重新预览后再执行");
        }

        var sourceRowLookup = sourceRows.ToDictionary(item => item.RowIndex);
        var rowsToMatch = rowIndexesRequiringCurrentMatch == null
            ? sourceRows
            : sourceRows.Where(item => rowIndexesRequiringCurrentMatch.Contains(item.RowIndex)).ToList();

        var lookup = existingSnapshot?.MatchLookup != null
            ? new Dictionary<int, MatchResult>(existingSnapshot.MatchLookup)
            : [];

        if (rowIndexesRequiringCurrentMatch != null)
        {
            foreach (var rowIndex in rowIndexesRequiringCurrentMatch)
            {
                // 这些行必须用服务端当前匹配结果覆盖，不能沿用客户端回传的预览决策。
                lookup.Remove(rowIndex);
            }
        }

        if (rowsToMatch.Count == 0)
        {
            return new ExecutionMatchSnapshot
            {
                MatchLookup = lookup,
                SourceRowLookup = sourceRowLookup
            };
        }

        var candidates = await _matchingCandidateProvider.GetCandidatesAsync(
            customerId,
            processId,
            machineModelId,
            scope,
            config.EmbeddingServiceId,
            hydrateEmbeddings: false);

        if (candidates.Count == 0)
        {
            return new ExecutionMatchSnapshot
            {
                MatchLookup = lookup,
                SourceRowLookup = sourceRowLookup
            };
        }

        var tpSession = await _textPipeline.CreateSessionAsync();
        var processedCandidates = BuildProcessedCandidates(candidates, tpSession);

        var sourceItems = rowsToMatch.Select(item => new MatchSource
        {
            Project = tpSession.Process(item.Project),
            Specification = tpSession.Process(item.Specification)
        }).ToList();

        BatchMatchResult batchResult;
        try
        {
            if (config.ExactMatchOnly || !ExactMatchShortcutResultFactory.RequiresSemanticMatching(sourceItems, processedCandidates, config))
            {
                batchResult = ExactMatchShortcutResultFactory.BuildBatchResult(sourceItems, processedCandidates, config);
            }
            else
            {
                await _matchingCandidateProvider.HydrateCandidateEmbeddingsAsync(
                    candidates,
                    config.EmbeddingServiceId,
                    config.MatchingMode,
                    cancellationToken);
                processedCandidates = BuildProcessedCandidates(candidates, tpSession);
                batchResult = await _matchingService.BatchMatchAsync(sourceItems, processedCandidates, config, progress: null, cancellationToken);
            }
        }
        catch (AiServiceUnavailableException ex)
        {
            throw Failure(400, $"Embedding 服务不可用: {ex.Reason}");
        }

        for (var index = 0; index < rowsToMatch.Count && index < batchResult.Results.Count; index++)
        {
            var result = batchResult.Results[index];
            if (!result.MatchedSpecId.HasValue)
            {
                continue;
            }

            lookup[rowsToMatch[index].RowIndex] = result;
        }

        return new ExecutionMatchSnapshot
        {
            MatchLookup = lookup,
            SourceRowLookup = sourceRowLookup
        };
    }


    private static List<MatchCandidate> BuildProcessedCandidates(
        IEnumerable<MatchCandidate> candidates,
        TextProcessingSession tpSession)
    {
        return candidates.Select(candidate => new MatchCandidate
        {
            SpecId = candidate.SpecId,
            Project = tpSession.Process(candidate.Project),
            Specification = tpSession.Process(candidate.Specification),
            Acceptance = candidate.Acceptance,
            Remark = candidate.Remark,
            Embedding = candidate.Embedding
        }).ToList();
    }
}
