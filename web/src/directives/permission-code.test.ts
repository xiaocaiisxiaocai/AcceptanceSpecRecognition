import { describe, expect, it, vi } from "vitest";
import { reactive } from "vue";

const state = reactive({ permissions: ["btn:a"] as string[] });

vi.mock("@/store/modules/user", () => ({
  useUserStoreHook: () => state
}));
vi.mock("@/utils/auth", () => ({
  hasPerms: (value: string | string[]) =>
    (Array.isArray(value) ? value : [value]).some(code =>
      state.permissions.includes(code)
    )
}));

import { createPermissionDirective } from "./permission-code";

type DirectiveHooks = {
  mounted: (el: HTMLElement, binding: { value: unknown }) => void;
  beforeUnmount: (el: HTMLElement) => void;
};

describe("permission directive", () => {
  it("卸载后应停止权限 watcher，不再响应权限变化", async () => {
    const directive = createPermissionDirective(
      "perms"
    ) as unknown as DirectiveHooks;
    const el = { style: { display: "" } } as unknown as HTMLElement;

    directive.mounted(el, { value: ["btn:a"] });
    // 回归：scope 必须被保存，卸载时才能停止 watcher（此前因判断 run 返回值而从未保存）
    expect(
      (el as unknown as { __permissionCodeScope__?: { active: boolean } })
        .__permissionCodeScope__?.active
    ).toBe(true);
    expect(el.style.display).toBe("");

    state.permissions = [];
    await Promise.resolve();
    await Promise.resolve();
    expect(el.style.display).toBe("none");

    directive.beforeUnmount(el);
    el.style.display = "";
    state.permissions = ["btn:a"];
    state.permissions = [];
    await Promise.resolve();
    await Promise.resolve();
    // watcher 已停止：卸载后的元素不应再被权限变化改写
    expect(el.style.display).toBe("");
  });
});
