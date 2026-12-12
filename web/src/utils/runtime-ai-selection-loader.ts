import {
  getAiServiceSelection,
  type AiServiceSelection
} from "@/api/ai-service";

export type RuntimeAiPurpose = "embedding" | "llm";

export type RuntimeAiPurposeLoadResult = {
  purpose: RuntimeAiPurpose;
  kind:
    | "success"
    | "response-error"
    | "transient-error"
    | "request-rejected"
    | "cancelled";
  selection: AiServiceSelection;
  error?: unknown;
};

export type RuntimeAiSelectionRefreshResult = {
  current: boolean;
  version: number;
  embedding?: AiServiceSelection;
  llm?: AiServiceSelection;
};

type SelectionRequest = typeof getAiServiceSelection;

type RuntimeAiSelectionWaitOptions = {
  signal?: AbortSignal;
  request?: SelectionRequest;
  retryDelayMs?: number;
  maxAttempts?: number;
  acceptCheckingWithServiceId?: boolean;
};

const isCancellationError = (error: unknown, signal?: AbortSignal) =>
  signal?.aborted === true ||
  (error instanceof Error &&
    (error.name === "CanceledError" || error.name === "AbortError"));

const getHttpStatus = (error: unknown): number | undefined => {
  if (typeof error !== "object" || error === null || !("response" in error)) {
    return undefined;
  }
  const response = error.response;
  if (typeof response !== "object" || response === null) return undefined;
  const status = (response as { status?: unknown }).status;
  return typeof status === "number" ? status : undefined;
};

/**
 * 只有可能自行恢复的失败才值得重试：无响应（网络中断/超时）、408、429 与 5xx。
 * 401/403 等其余 4xx 表示会话失效、无权限或请求本身无效，重试只会反复触发刷新令牌与告警。
 */
export const isRetryableAiSelectionError = (error: unknown) => {
  const status = getHttpStatus(error);
  if (status === undefined) return true;
  return status === 408 || status === 429 || status >= 500;
};

const getRejectedSelectionMessage = (error: unknown, label: string) => {
  const status = getHttpStatus(error);
  if (status === 401) return `登录状态已失效，无法检测 ${label} 服务`;
  if (status === 403) return `当前账号无权检测 ${label} 服务`;
  return `${label} 服务状态检测请求被拒绝`;
};

const waitForRetry = (delayMs: number, signal?: AbortSignal) =>
  new Promise<void>((resolve, reject) => {
    if (signal?.aborted) {
      const error = new Error("AI 服务状态检测已取消");
      error.name = "AbortError";
      reject(error);
      return;
    }

    const timer = globalThis.setTimeout(() => {
      signal?.removeEventListener("abort", handleAbort);
      resolve();
    }, delayMs);
    const handleAbort = () => {
      globalThis.clearTimeout(timer);
      signal?.removeEventListener("abort", handleAbort);
      const error = new Error("AI 服务状态检测已取消");
      error.name = "AbortError";
      reject(error);
    };
    signal?.addEventListener("abort", handleAbort, { once: true });
  });

/**
 * 在用户已经开启 AI 辅助时，为短暂的 checking 状态留出有限恢复窗口。
 * 该等待只用于即将发起的业务动作，避免后台探测刚启动就误降级为规则识别。
 */
export const waitForRuntimeAiSelection = async (
  purpose: RuntimeAiPurpose,
  {
    signal,
    request = getAiServiceSelection,
    retryDelayMs = 350,
    maxAttempts = 16,
    acceptCheckingWithServiceId = false
  }: RuntimeAiSelectionWaitOptions = {}
) => {
  let lastSelection: AiServiceSelection = { status: "checking" };

  for (let attempt = 0; attempt < Math.max(1, maxAttempts); attempt += 1) {
    let response: Awaited<ReturnType<SelectionRequest>>;
    try {
      response = await request(purpose, signal);
    } catch (error) {
      if (isCancellationError(error, signal)) throw error;
      if (!isRetryableAiSelectionError(error)) throw error;
      if (attempt >= Math.max(1, maxAttempts) - 1) throw error;
      await waitForRetry(retryDelayMs, signal);
      continue;
    }
    if (response.code !== 0) {
      return {
        status: "unavailable",
        message: response.message || "AI 服务当前不可用"
      } satisfies AiServiceSelection;
    }

    lastSelection = response.data;
    if (lastSelection.status !== "checking") return lastSelection;
    if (acceptCheckingWithServiceId && lastSelection.serviceId != null) {
      return lastSelection;
    }
    if (attempt < Math.max(1, maxAttempts) - 1) {
      await waitForRetry(retryDelayMs, signal);
    }
  }

  return lastSelection;
};

/**
 * Independently resolves every AI purpose so a failed LLM status request never
 * hides a healthy Embedding service (and vice versa).
 */
export const loadRuntimeAiSelectionsSettled = async (
  purposes: readonly RuntimeAiPurpose[],
  signal?: AbortSignal,
  request: SelectionRequest = getAiServiceSelection
) => {
  const settled = await Promise.allSettled(
    purposes.map(purpose => request(purpose, signal))
  );

  return settled.map<RuntimeAiPurposeLoadResult>((result, index) => {
    const purpose = purposes[index];
    if (result.status === "rejected") {
      if (isCancellationError(result.reason, signal)) {
        return {
          purpose,
          kind: "cancelled",
          selection: { status: "checking" },
          error: result.reason
        };
      }
      if (!isRetryableAiSelectionError(result.reason)) {
        return {
          purpose,
          kind: "request-rejected",
          selection: {
            status: "unavailable",
            message: getRejectedSelectionMessage(
              result.reason,
              purpose === "embedding" ? "Embedding" : "LLM"
            )
          },
          error: result.reason
        };
      }
      return {
        purpose,
        kind: "transient-error",
        selection: {
          status: "checking",
          message: `${purpose === "embedding" ? "Embedding" : "LLM"} 服务状态暂时无法确认，正在重试`
        },
        error: result.reason
      };
    }

    if (result.value.code !== 0) {
      return {
        purpose,
        kind: "response-error",
        selection: {
          status: "unavailable",
          message: result.value.message || "AI 服务当前不可用"
        }
      };
    }

    return {
      purpose,
      kind: "success",
      selection: result.value.data
    };
  });
};

/**
 * 任一用途的检测请求被服务端明确拒绝（会话失效/无权限）时不应继续后台轮询，
 * 待用户重新登录或点击"重新检测"后再发起。
 */
export const hasRejectedRuntimeAiRequest = (
  results: readonly RuntimeAiPurposeLoadResult[]
) => results.some(result => result.kind === "request-rejected");

export const getRuntimeAiPurposeResult = (
  results: readonly RuntimeAiPurposeLoadResult[],
  purpose: RuntimeAiPurpose
) => results.find(result => result.purpose === purpose);
