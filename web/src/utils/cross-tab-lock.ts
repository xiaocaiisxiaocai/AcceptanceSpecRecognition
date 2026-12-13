/**
 * 跨标签页互斥锁。
 *
 * 优先使用 Web Locks API；HTTP 内网部署（非安全上下文）下该 API 不存在，
 * 此时退回到基于 localStorage 的租约锁，避免多个标签同时携带同一个 RefreshToken
 * 刷新而触发后端的重放检测（会撤销整个会话族并导致所有标签被登出）。
 */

type LockStorage = Pick<Storage, "getItem" | "setItem" | "removeItem">;

export interface CrossTabLockOptions {
  /** 租约有效期，持有者崩溃后其他标签可在到期后接管。 */
  leaseMs?: number;
  /** 最长等待时间，超时后放弃互斥直接执行，避免永久卡死。 */
  maxWaitMs?: number;
  pollMs?: number;
  storage?: LockStorage | null;
  locks?: {
    request: <T>(name: string, cb: () => Promise<T>) => Promise<T>;
  } | null;
}

let lockSequence = 0;
/** 每次获取锁使用独立标识：同一标签内的并发调用也必须互斥。 */
const createOwnerId = () =>
  `${Date.now().toString(36)}-${Math.random().toString(36).slice(2)}-${lockSequence++}`;

const sleep = (ms: number) =>
  new Promise<void>(resolve => setTimeout(resolve, ms));

function resolveStorage(): LockStorage | null {
  try {
    return typeof localStorage === "undefined" ? null : localStorage;
  } catch {
    return null;
  }
}

function readLease(storage: LockStorage, key: string) {
  const raw = storage.getItem(key);
  if (!raw) return null;
  const separator = raw.lastIndexOf("|");
  if (separator < 0) return null;
  return {
    owner: raw.slice(0, separator),
    expiresAt: Number(raw.slice(separator + 1))
  };
}

export async function withCrossTabLock<T>(
  name: string,
  operation: () => Promise<T>,
  options: CrossTabLockOptions = {}
): Promise<T> {
  const locks =
    options.locks === undefined
      ? typeof navigator !== "undefined"
        ? (navigator.locks as CrossTabLockOptions["locks"])
        : null
      : options.locks;
  if (locks) {
    return locks.request(name, operation);
  }

  const storage =
    options.storage === undefined ? resolveStorage() : options.storage;
  if (!storage) {
    return operation();
  }

  const key = `cross-tab-lock:${name}`;
  const leaseMs = options.leaseMs ?? 15000;
  const maxWaitMs = options.maxWaitMs ?? 20000;
  const pollMs = options.pollMs ?? 50;
  const deadline = Date.now() + maxWaitMs;
  const ownerId = createOwnerId();
  let acquired = false;

  try {
    while (Date.now() < deadline) {
      const current = readLease(storage, key);
      if (
        !current ||
        current.owner === ownerId ||
        current.expiresAt <= Date.now()
      ) {
        storage.setItem(key, `${ownerId}|${Date.now() + leaseMs}`);
        // 先写后读确认：两个标签几乎同时写入时，后写入者胜出，先写者读到他人标识后继续等待。
        await sleep(pollMs);
        if (readLease(storage, key)?.owner === ownerId) {
          acquired = true;
          break;
        }
      } else {
        await sleep(pollMs);
      }
    }
    return await operation();
  } finally {
    if (acquired && readLease(storage, key)?.owner === ownerId) {
      storage.removeItem(key);
    }
  }
}
