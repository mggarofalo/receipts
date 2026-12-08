import { isAbortError } from "@/lib/auth";
import { extractErrorMessage } from "@/lib/problem-details";

/** The most receipt IDs either bulk YNAB endpoint accepts in one request. */
export const BULK_YNAB_CHUNK_SIZE = 100;

export interface ChunkProgress {
  done: number;
  total: number;
}

/**
 * A chunked bulk action stopped partway. Problem-shaped (`title`, `detail`) so
 * `extractErrorMessage` shows how far it got along with the request's reason.
 */
export class BulkChunkError extends Error {
  readonly title = "Bulk action stopped";
  readonly detail: string;
  readonly processed: number;
  readonly total: number;

  constructor(processed: number, total: number, cause: unknown) {
    const reason =
      extractErrorMessage(cause) ??
      (cause instanceof Error ? cause.message : undefined);
    const detail = `Stopped after ${processed} of ${total} receipts.${reason ? ` ${reason}` : ""}`;
    super(detail, { cause });
    this.name = "BulkChunkError";
    this.detail = detail;
    this.processed = processed;
    this.total = total;
  }
}

/**
 * Sends `ids` in requests of at most `size`, one after another, and returns
 * every request's results in order. When a request after the first fails, no
 * further request is sent and a `BulkChunkError` says how many were processed.
 */
export async function sendInChunks<T>(
  ids: readonly string[],
  send: (chunk: string[]) => Promise<T[]>,
  onProgress?: (progress: ChunkProgress) => void,
  size = BULK_YNAB_CHUNK_SIZE,
): Promise<T[]> {
  const results: T[] = [];
  for (let start = 0; start < ids.length; start += size) {
    const chunk = ids.slice(start, start + size);
    try {
      results.push(...(await send(chunk)));
    } catch (error) {
      if (start === 0 || isAbortError(error)) throw error;
      throw new BulkChunkError(start, ids.length, error);
    }
    onProgress?.({ done: start + chunk.length, total: ids.length });
  }
  return results;
}
