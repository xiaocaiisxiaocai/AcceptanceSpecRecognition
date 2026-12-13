import { describe, expect, it, vi } from "vitest";

// 避免加载 http → store → router 链路（测试环境无 VITE_ROUTER_HISTORY）
vi.mock("@/api/matching", () => ({
  DEFAULT_RECALL_TOP_K: 2,
  MAX_RECALL_TOP_K: 10
}));
vi.mock("@/api/ai-service", () => ({
  AiServicePurpose: { None: 0, Llm: 1, Embedding: 2 },
  AiServiceType: { OpenAI: 0, AzureOpenAI: 1, Ollama: 2, LMStudio: 3 }
}));

import {
  buildUpdateAiServicePayload,
  createEditAiServiceFormData
} from "./form";

const detail = {
  id: 1,
  rowVersion: "rv",
  name: "svc",
  serviceType: 1,
  purpose: 1,
  priority: 0,
  endpoint: "http://x",
  apiKey: "sk-a***wxyz"
} as never;

describe("ai service form api key", () => {
  it("编辑时不回显脱敏 Key，留空不提交 apiKey", () => {
    const form = createEditAiServiceFormData(detail);
    expect(form.apiKey).toBe("");
    expect(
      buildUpdateAiServicePayload(form, "sk-a***wxyz").apiKey
    ).toBeUndefined();
  });

  it("填写新 Key 才提交，且不会提交脱敏串", () => {
    const form = createEditAiServiceFormData(detail);
    form.apiKey = "sk-new";
    expect(buildUpdateAiServicePayload(form, "sk-a***wxyz").apiKey).toBe(
      "sk-new"
    );
    form.apiKey = "sk-a***wxyz";
    expect(
      buildUpdateAiServicePayload(form, "sk-a***wxyz").apiKey
    ).toBeUndefined();
  });
});
