import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";

const project = vi.hoisted(() => ({ tenantId: "PROJ1" as string | null }));
vi.mock("@seliseblocks/genesis-os", () => ({
  tStatic: (_module: string, key: string) => key,
  useProjectStore: { getState: () => ({ selectedProject: project.tenantId ? { tenantId: project.tenantId } : null }) },
}));
const session = vi.hoisted(() => ({ refresh: vi.fn() }));
vi.mock("@/lib/http-client", () => ({
  getRuntimeEnv: (key: string) => ({ BLOCKS_FUNCTIONS_BASE_URL: "https://blocks.test/", BLOCKS_X_BLOCKS_KEY: "ROOTKEY" })[key] ?? "",
  api: { logic: { withSessionLock: (fn: () => Promise<void>) => fn(), refreshWithinSessionLock: () => session.refresh() } },
}));

import { fnOpenStream, fnRequest, FnServiceError } from "@/modules/logic/function-app/services/fn-service.client";
import { errorInfo } from "@/modules/logic/function-app/utils/errors";

const json = (status: number, body: unknown) => new Response(body === undefined ? null : JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });

describe("fn-service client", () => {
  const fetchMock = vi.fn<typeof fetch>();

  beforeEach(() => {
    project.tenantId = "PROJ1";
    fetchMock.mockReset();
    session.refresh.mockReset().mockResolvedValue(undefined);
    vi.stubGlobal("fetch", fetchMock);
  });

  afterEach(() => vi.unstubAllGlobals());

  it("CallsTheManagePath_WithTheRootKeyAndTheSession_LikeEveryConsoleCall", async () => {
    fetchMock.mockResolvedValue(json(202, { deployId: "d1" }));

    const answer = await fnRequest<{ deployId: string }>("/deploys", { method: "POST", body: { commitId: "c1" } });

    expect(answer.deployId).toBe("d1");
    const [url, init] = fetchMock.mock.calls[0];
    expect(url).toBe("https://blocks.test/api/fn/manage/deploys");
    expect(init?.method).toBe("POST");
    expect(init?.credentials).toBe("include");
    expect((init?.headers as Record<string, string>)["x-blocks-key"]).toBe("ROOTKEY");
    expect(init?.body).toBe(JSON.stringify({ commitId: "c1" }));
  });

  it("RenewsTheSessionOnce_On401_AndAsksAgain", async () => {
    fetchMock.mockResolvedValueOnce(json(401, { code: "FN_UNAUTHORIZED", message: "no" })).mockResolvedValueOnce(json(200, { state: "running" }));

    expect(await fnRequest("/status")).toEqual({ state: "running" });
    expect(session.refresh).toHaveBeenCalledTimes(1);
    expect(fetchMock).toHaveBeenCalledTimes(2);
  });

  it.each([
    [401, "FN_UNAUTHORIZED"],
    [403, "FN_FORBIDDEN"],
    [429, "FN_RATE_LIMITED"],
    [503, "FN_PROJECT_NOT_READY"],
    [503, "FN_ACCESS_UNAVAILABLE"],
    [503, "FN_COMMIT_INCOMPLETE"],
  ])("GivesAClearTextFor_%s_%s", async (status, code) => {
    fetchMock.mockResolvedValue(json(status, { code, message: "server words", fix: "f", requestId: "r" }));

    const error = await fnRequest("/status").catch((error: unknown) => error);

    expect(error).toBeInstanceOf(FnServiceError);
    expect(errorInfo(error)).toMatchObject({ status, code, message: `FN_SERVICE.${code}` });
  });

  it("KeepsTheServiceMessage_ForOtherCodes", async () => {
    fetchMock.mockResolvedValue(json(409, { code: "FN_TENANT_CONFLICT", message: "Another change is running." }));

    expect(errorInfo(await fnRequest("/rollback", { method: "POST" }).catch((error: unknown) => error))).toMatchObject({ status: 409, message: "Another change is running." });
  });

  it("DeployRefusals_KeepTheRunningDeployAndTheRetryTime", async () => {
    const active = { deployId: "d7", kind: "deploy", status: "running", stage: "building", createdAt: "2026-12-11T10:00:00Z" };
    fetchMock.mockResolvedValueOnce(json(409, { code: "FN_DEPLOY_IN_PROGRESS", message: "A deploy is already running for this project.", activeDeploy: active }));
    const busy = (await fnRequest("/deploys", { method: "POST", body: { commitId: "c1" } }).catch((error: unknown) => error)) as FnServiceError;
    expect(busy.activeDeploy).toEqual(active);
    expect(errorInfo(busy)).toMatchObject({ status: 409, code: "FN_DEPLOY_IN_PROGRESS", message: "A deploy is already running for this project." });

    const limited = new Response(JSON.stringify({ code: "FN_DEPLOY_RATE_LIMIT", message: "This project has reached 20 builds in the last hour." }), { status: 429, headers: { "Content-Type": "application/json", "Retry-After": "120" } });
    fetchMock.mockResolvedValueOnce(limited);
    const error = (await fnRequest("/deploys", { method: "POST", body: { commitId: "c1" } }).catch((error: unknown) => error)) as FnServiceError;
    expect(error.retryAfterSeconds).toBe(120);
    expect(errorInfo(error).message).toBe("This project has reached 20 builds in the last hour.");
  });

  it("NoAnswer_IsStatus0_WithAClearText", async () => {
    fetchMock.mockRejectedValue(new TypeError("Failed to fetch"));

    expect(errorInfo(await fnRequest("/live").catch((error: unknown) => error))).toMatchObject({ status: 0, message: "FN_SERVICE.UNREACHABLE" });
  });

  it("NoProject_SendsNothing", async () => {
    project.tenantId = null;

    expect(errorInfo(await fnRequest("/live").catch((error: unknown) => error)).message).toBe("FN_SERVICE.NO_PROJECT");
    expect(fetchMock).not.toHaveBeenCalled();
  });

  it("OpensAStream_WithLastEventId_WhenResuming", async () => {
    fetchMock.mockResolvedValue(new Response("event: stage\ndata: {}\n\n", { status: 200, headers: { "Content-Type": "text/event-stream" } }));

    await fnOpenStream("/deploys/d1/events", new AbortController().signal, "t1/running/building");

    const headers = fetchMock.mock.calls[0][1]?.headers as Record<string, string>;
    expect(headers.Accept).toBe("text/event-stream");
    expect(headers["Last-Event-ID"]).toBe("t1/running/building");
  });
});
