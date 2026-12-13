import { describe, expect, it } from "vitest";
import { mapWithConcurrency, runSerialByKey } from "./serial-queue";

describe("runSerialByKey", () => {
  it("同一 key 的任务按调用顺序串行执行", async () => {
    const order: string[] = [];
    const make = (name: string, ms: number) => () =>
      new Promise<void>(resolve => {
        order.push(`start-${name}`);
        setTimeout(() => {
          order.push(`end-${name}`);
          resolve();
        }, ms);
      });

    await Promise.all([
      runSerialByKey(1, make("a", 30)),
      runSerialByKey(1, make("b", 1)),
      runSerialByKey(1, make("c", 1))
    ]);

    expect(order).toEqual([
      "start-a",
      "end-a",
      "start-b",
      "end-b",
      "start-c",
      "end-c"
    ]);
  });

  it("前一个任务失败不影响后续任务", async () => {
    const failed = runSerialByKey(2, async () => {
      throw new Error("x");
    });
    await expect(failed).rejects.toThrow("x");
    await expect(runSerialByKey(2, async () => "ok")).resolves.toBe("ok");
  });

  it("mapWithConcurrency 限制并发并保持结果顺序", async () => {
    let running = 0;
    let max = 0;
    const result = await mapWithConcurrency([1, 2, 3, 4, 5, 6], 2, async n => {
      running++;
      max = Math.max(max, running);
      await new Promise(resolve => setTimeout(resolve, 5));
      running--;
      return n * 2;
    });
    expect(result).toEqual([2, 4, 6, 8, 10, 12]);
    expect(max).toBeLessThanOrEqual(2);
  });
});
