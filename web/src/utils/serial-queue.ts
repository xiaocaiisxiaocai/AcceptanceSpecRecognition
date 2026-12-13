/**
 * 按 key 串行执行异步任务：同一 key 的任务按调用顺序依次执行，不同 key 互不影响。
 * 用于表格行内联编辑等“每次变更立即保存”的场景，避免并发请求乱序落库。
 */
const tails = new Map<string | number, Promise<unknown>>();

export function runSerialByKey<T>(
  key: string | number,
  task: () => Promise<T>
): Promise<T> {
  const previous = tails.get(key) ?? Promise.resolve();
  const next = previous.then(task, task);
  const tail = next.catch(() => undefined);
  tails.set(key, tail);
  void tail.then(() => {
    if (tails.get(key) === tail) tails.delete(key);
  });
  return next;
}

/** 以有限并发度映射异步任务，结果顺序与输入一致。 */
export async function mapWithConcurrency<T, R>(
  items: readonly T[],
  concurrency: number,
  worker: (item: T) => Promise<R>
): Promise<R[]> {
  const results = new Array<R>(items.length);
  let cursor = 0;
  const run = async () => {
    while (cursor < items.length) {
      const index = cursor++;
      results[index] = await worker(items[index]);
    }
  };
  await Promise.all(
    Array.from(
      { length: Math.max(1, Math.min(concurrency, items.length)) },
      run
    )
  );
  return results;
}
