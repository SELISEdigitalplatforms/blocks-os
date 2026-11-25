/**
 * Single-record calls of the Data tab's row actions, on the REST playground's transport (`sendRestRequest`): same
 * origin, the session cookie, `x-blocks-key`, the path guard and one refresh-and-retry on 401. They never throw.
 */
import { readProblem, type ProblemSummary } from "@/modules/data/data-gateway/rest/problem-details";
import {
  RestPathError,
  sendRestRequest,
  type RestRequest,
} from "@/modules/data/data-gateway/rest/rest-client";

export type RecordFailure =
  | { ok: false; kind: "status"; status: number; problem: ProblemSummary | null; traceId?: string }
  | { ok: false; kind: "no-response" }
  | { ok: false; kind: "aborted" }
  | { ok: false; kind: "path-refused" };

/** A loaded record: the parsed object and its raw text, which keeps number tokens as written. */
export type GetRecordResult =
  { ok: true; record: Record<string, unknown>; bodyText: string } | RecordFailure;

export type WriteRecordResult = { ok: true } | RecordFailure;

/**
 * The record's path relative to the gateway base, the id as one encoded segment; null when the id can't be encoded
 * (a lone surrogate makes `encodeURIComponent` throw).
 */
export function recordPath(entity: string, itemId: string): string | null {
  try {
    return `/${entity}/${encodeURIComponent(itemId)}`;
  } catch {
    return null;
  }
}

function readTraceId(bodyText: string): string | undefined {
  try {
    const body: unknown = JSON.parse(bodyText);
    const traceId =
      typeof body === "object" && body !== null
        ? (body as { traceId?: unknown }).traceId
        : undefined;
    return typeof traceId === "string" && traceId ? traceId : undefined;
  } catch {
    return undefined;
  }
}

type Sent = { ok: true; bodyText: string } | RecordFailure;

async function send(
  req: Omit<RestRequest, "path"> & { path: string | null },
  signal?: AbortSignal,
): Promise<Sent> {
  const { path } = req;
  if (path === null) return { ok: false, kind: "path-refused" };
  let response;
  try {
    response = await sendRestRequest({ ...req, path }, signal);
  } catch (error) {
    if (error instanceof RestPathError) return { ok: false, kind: "path-refused" };
    // sendRestRequest throws nothing else; an unexpected error is reported like a lost request.
    return { ok: false, kind: "no-response" };
  }
  if (response.kind === "aborted") return { ok: false, kind: "aborted" };
  if (response.kind === "no-response") return { ok: false, kind: "no-response" };
  if (response.status >= 200 && response.status < 300)
    return { ok: true, bodyText: response.bodyText };

  const traceId = readTraceId(response.bodyText);
  return {
    ok: false,
    kind: "status",
    status: response.status,
    problem: readProblem(response.contentType, response.bodyText),
    ...(traceId !== undefined && { traceId }),
  };
}

/** `GET /{entity}/{id}?select=…`; `select` names the fields to read (PII is left out by the caller). */
export async function getRecord(
  entity: string,
  itemId: string,
  select: string[],
  signal?: AbortSignal,
): Promise<GetRecordResult> {
  const sent = await send(
    {
      method: "GET",
      path: recordPath(entity, itemId),
      query: select.length ? [["select", select.join(",")]] : [],
    },
    signal,
  );
  if (!sent.ok) return sent;
  try {
    const record: unknown = JSON.parse(sent.bodyText);
    if (typeof record === "object" && record !== null && !Array.isArray(record)) {
      return { ok: true, record: record as Record<string, unknown>, bodyText: sent.bodyText };
    }
  } catch {
    // Not JSON: reported below like any other unexpected answer.
  }
  return { ok: false, kind: "status", status: 200, problem: null };
}

/** `PATCH /{entity}/{id}` with a JSON body of only the changed fields. Never aborted. */
export async function updateRecord(
  entity: string,
  itemId: string,
  body: string,
): Promise<WriteRecordResult> {
  const sent = await send({ method: "PATCH", path: recordPath(entity, itemId), query: [], body });
  return sent.ok ? { ok: true } : sent;
}

/** `DELETE /{entity}/{id}` with no query string and no body: a soft delete (archive). Never aborted. */
export async function deleteRecord(entity: string, itemId: string): Promise<WriteRecordResult> {
  const sent = await send({ method: "DELETE", path: recordPath(entity, itemId), query: [] });
  return sent.ok ? { ok: true } : sent;
}
