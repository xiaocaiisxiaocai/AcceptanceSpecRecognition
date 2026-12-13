import { describe, expect, it } from "vitest";
import { withCrossTabLock } from "./cross-tab-lock";

const createStorage = () => {
  const map = new Map<string, string>();
  return {
    getItem: (key: string) => map.get(key) ?? null,
    setItem: (key: string, value: string) => void map.set(key, value),
    removeItem: (key: string) => void map.delete(key)
  };
};

describe("withCrossTabLock", () => {
  it("没有 Web Locks 时，同一存储上的并发操作应被串行化", async () => {
    const storage = createStorage();
    let running = 0;
    let maxRunning = 0;
    const order: number[] = [];
    const task = (id: number) => async () => {
      running++;
      maxRunning = Math.max(maxRunning, running);
      await new Promise(resolve => setTimeout(resolve, 20));
      order.push(id);
      running--;
      return id;
    };

    const results = await Promise.all(
      [1, 2, 3].map(id =>
        withCrossTabLock("t", task(id), { storage, locks: null, pollMs: 5 })
      )
    );

    expect(results).toEqual([1, 2, 3]);
    expect(maxRunning).toBe(1);
  });

  it("持有者崩溃留下的过期租约不应永久阻塞", async () => {
    const storage = createStorage();
    storage.setItem("cross-tab-lock:t", `dead-owner|${Date.now() - 1}`);

    const result = await withCrossTabLock("t", async () => "ok", {
      storage,
      locks: null,
      pollMs: 5
    });

    expect(result).toBe("ok");
  });

  it("没有任何存储时直接执行", async () => {
    expect(
      await withCrossTabLock("t", async () => 1, { storage: null, locks: null })
    ).toBe(1);
  });
});
