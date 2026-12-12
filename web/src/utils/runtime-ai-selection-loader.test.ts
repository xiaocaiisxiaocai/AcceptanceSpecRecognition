import { describe, expect, it, vi } from "vitest";

vi.mock("@/api/ai-service", () => ({
  getAiServiceSelection: vi.fn()
}));

import {
  getRuntimeAiPurposeResult,
  hasRejectedRuntimeAiRequest,
  isRetryableAiSelectionError,
  loadRuntimeAiSelectionsSettled,
  waitForRuntimeAiSelection
} from "./runtime-ai-selection-loader";

const httpError = (status: number) =>
  Object.assign(new Error(`Request failed with status code ${status}`), {
    name: "AxiosError",
    response: { status }
  });

describe("runtime AI selection loader", () => {
  it("isolates a failed purpose from a healthy purpose", async () => {
    const request = vi.fn(async (purpose: "embedding" | "llm") => {
      if (purpose === "llm") throw new TypeError("network unavailable");
      return {
        code: 0,
        message: "",
        data: { status: "available" as const, serviceId: 7 }
      };
    });

    const results = await loadRuntimeAiSelectionsSettled(
      ["embedding", "llm"],
      undefined,
      request
    );

    expect(getRuntimeAiPurposeResult(results, "embedding")).toMatchObject({
      kind: "success",
      selection: { status: "available", serviceId: 7 }
    });
    expect(getRuntimeAiPurposeResult(results, "llm")).toMatchObject({
      kind: "transient-error",
      selection: { status: "checking" }
    });
  });

  it("treats an application response error as unavailable", async () => {
    const results = await loadRuntimeAiSelectionsSettled(
      ["embedding"],
      undefined,
      vi.fn().mockResolvedValue({ code: 503, message: "not configured" })
    );

    expect(results[0]).toMatchObject({
      kind: "response-error",
      selection: { status: "unavailable", message: "not configured" }
    });
  });

  it("marks an aborted request as cancelled rather than unavailable", async () => {
    const controller = new AbortController();
    controller.abort();
    const error = new DOMException("aborted", "AbortError");
    const results = await loadRuntimeAiSelectionsSettled(
      ["llm"],
      controller.signal,
      vi.fn().mockRejectedValue(error)
    );

    expect(results[0]).toMatchObject({
      kind: "cancelled",
      selection: { status: "checking" }
    });
  });

  it("retries a transient status error before accepting an available service", async () => {
    const request = vi
      .fn()
      .mockRejectedValueOnce(new TypeError("temporary network error"))
      .mockResolvedValueOnce({
        code: 0,
        data: { status: "available", serviceId: 19 }
      });

    await expect(
      waitForRuntimeAiSelection("llm", {
        request,
        retryDelayMs: 0,
        maxAttempts: 2
      })
    ).resolves.toEqual({ status: "available", serviceId: 19 });
    expect(request).toHaveBeenCalledTimes(2);
  });

  it("waits for checking to settle instead of returning a stale warning", async () => {
    const request = vi
      .fn()
      .mockResolvedValueOnce({
        code: 0,
        data: {
          status: "checking",
          serviceId: 23,
          name: "qwen2.5:14b"
        }
      })
      .mockResolvedValueOnce({
        code: 0,
        data: {
          status: "available",
          serviceId: 23,
          name: "qwen2.5:14b"
        }
      });

    await expect(
      waitForRuntimeAiSelection("llm", {
        request,
        retryDelayMs: 0,
        maxAttempts: 2
      })
    ).resolves.toMatchObject({
      status: "available",
      serviceId: 23,
      name: "qwen2.5:14b"
    });
    expect(request).toHaveBeenCalledTimes(2);
  });

  it("returns checking immediately when an explicit service can be attempted", async () => {
    const request = vi.fn().mockResolvedValue({
      code: 0,
      data: { status: "checking", serviceId: 42 }
    });

    await expect(
      waitForRuntimeAiSelection("llm", {
        request,
        acceptCheckingWithServiceId: true
      })
    ).resolves.toEqual({ status: "checking", serviceId: 42 });
    expect(request).toHaveBeenCalledTimes(1);
  });
  it.each([401, 403, 400])(
    "stops waiting immediately when the status request is rejected with %i",
    async status => {
      const request = vi.fn().mockRejectedValue(httpError(status));

      await expect(
        waitForRuntimeAiSelection("embedding", {
          request,
          retryDelayMs: 0,
          maxAttempts: 16
        })
      ).rejects.toMatchObject({ response: { status } });
      expect(request).toHaveBeenCalledTimes(1);
    }
  );

  it.each([503, 429, 408])(
    "keeps retrying a recoverable %i status error",
    async status => {
      const request = vi
        .fn()
        .mockRejectedValueOnce(httpError(status))
        .mockResolvedValueOnce({
          code: 0,
          data: { status: "available", serviceId: 31 }
        });

      await expect(
        waitForRuntimeAiSelection("llm", {
          request,
          retryDelayMs: 0,
          maxAttempts: 3
        })
      ).resolves.toEqual({ status: "available", serviceId: 31 });
      expect(request).toHaveBeenCalledTimes(2);
    }
  );

  it("classifies an authentication rejection as unavailable and stops background polling", async () => {
    const results = await loadRuntimeAiSelectionsSettled(
      ["embedding", "llm"],
      undefined,
      vi.fn(async (purpose: "embedding" | "llm") => {
        if (purpose === "embedding") throw httpError(401);
        return {
          code: 0,
          message: "",
          data: { status: "available" as const, serviceId: 5 }
        };
      })
    );

    expect(getRuntimeAiPurposeResult(results, "embedding")).toMatchObject({
      kind: "request-rejected",
      selection: {
        status: "unavailable",
        message: "登录状态已失效，无法检测 Embedding 服务"
      }
    });
    expect(getRuntimeAiPurposeResult(results, "llm")).toMatchObject({
      kind: "success"
    });
    expect(hasRejectedRuntimeAiRequest(results)).toBe(true);
  });

  it("does not treat network failures as rejected requests", async () => {
    const results = await loadRuntimeAiSelectionsSettled(
      ["llm"],
      undefined,
      vi.fn().mockRejectedValue(new TypeError("network unavailable"))
    );

    expect(results[0]?.kind).toBe("transient-error");
    expect(hasRejectedRuntimeAiRequest(results)).toBe(false);
    expect(isRetryableAiSelectionError(new TypeError("offline"))).toBe(true);
    expect(isRetryableAiSelectionError(httpError(403))).toBe(false);
  });
});
