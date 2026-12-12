import { expect, type Page } from "@playwright/test";

/**
 * 合成会话下的业务归属上下文：账号锁定在单一部门，无需手动选择。
 * 导入、智能填充与规格页在拿到业务归属后才渲染上传区或加载分组（1c30f6a 按业务部门隔离）。
 */
export const syntheticBusinessOrgContext = {
  requiresSelection: false,
  currentOrgUnitId: 2,
  currentOrgUnitName: "E2E 业务部门",
  isCompanyFallback: false,
  options: []
} as const;

/**
 * 为伪造登录会话补齐部门相关接口，避免真实 API 以 401/CSRF 拒绝合成令牌后页面停在加载失败状态。
 */
export async function installSyntheticBusinessOrgRoutes(page: Page) {
  await page.route(/\/api\/org-units\/business-context(?:\?.*)?$/, route =>
    route.fulfill({
      contentType: "application/json",
      body: JSON.stringify({
        code: 0,
        message: "",
        data: syntheticBusinessOrgContext
      })
    })
  );
  await page.route(/\/api\/org-units\/flat(?:\?.*)?$/, route =>
    route.fulfill({
      contentType: "application/json",
      body: JSON.stringify({ code: 0, message: "", data: [] })
    })
  );
}

const escapeRegExp = (value: string) =>
  value.replace(/[.*+?^${}()|[\]\\]/g, "\\$&");

type BusinessOrgContextResponse = {
  code: number;
  message?: string;
  data: {
    requiresSelection: boolean;
    currentOrgUnitId?: number;
    options: Array<{ id: number; name: string }>;
  };
};

/**
 * 真实会话上传前确定业务归属并返回部门 ID：需要选择时（如管理员）选择第一个可选部门，
 * 已锁定时使用当前部门。返回后上传区已渲染，可直接 setInputFiles。
 * 管理员手工新增规格时同样必须携带该部门 ID，才能与上传文件处于同一隔离范围。
 */
export async function ensureBusinessOrgSelected(
  page: Page,
  accessToken: string
): Promise<number> {
  const response = await page.request.get("/api/org-units/business-context", {
    headers: { Authorization: `Bearer ${accessToken}` }
  });
  expect(response.ok()).toBeTruthy();
  const body = (await response.json()) as BusinessOrgContextResponse;
  expect(body.code, body.message).toBe(0);

  const bar = page.locator(".business-org-bar").first();
  await expect(bar).toBeVisible();
  await expect(bar.locator(".business-org-loading")).toHaveCount(0);
  await expect(bar.locator(".business-org-error")).toHaveCount(0);

  let orgUnitId: number;
  if (body.data.requiresSelection) {
    const target = body.data.options[0];
    expect(target, "业务归属上下文要求选择部门，但没有可选部门").toBeDefined();
    orgUnitId = target!.id;
    await bar.locator(".business-org-select").click();
    const option = page
      .locator(".el-select-dropdown:visible .el-select-dropdown__item")
      // 选项文本为"全角空格缩进 + 部门名"，按完整名称匹配，避免部门名互为子串时选错
      .filter({
        hasText: new RegExp(`^[\\s\u3000]*${escapeRegExp(target!.name)}$`)
      })
      .first();
    await expect(option).toBeVisible();
    await option.click();
  } else {
    expect(body.data.currentOrgUnitId).toBeDefined();
    orgUnitId = body.data.currentOrgUnitId!;
  }

  await expect(page.locator(".app-upload-zone").first()).toBeVisible();
  return orgUnitId;
}
