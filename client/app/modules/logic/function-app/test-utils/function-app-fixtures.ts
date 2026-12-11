import { vi } from "vitest";
import type { IFunctionAppSettings, IWorkingCopy } from "@/modules/logic/function-app/types/function-app.types";

/** Every service method as a mock; tests set what they need. */
export const createServiceMock = () => ({
  getWorkspace: vi.fn(),
  getFile: vi.fn(),
  saveFile: vi.fn(),
  deleteFile: vi.fn(),
  getDiff: vi.fn().mockResolvedValue([]),
  getHistory: vi.fn().mockResolvedValue({ items: [], totalCount: 0 }),
  getCommit: vi.fn(),
  deploy: vi.fn(),
  getDeploys: vi.fn().mockResolvedValue({ items: [], totalCount: 0 }),
  getDeploy: vi.fn(),
  getDeployLockfile: vi.fn().mockResolvedValue(null),
  recordLive: vi.fn(),
  rollback: vi.fn(),
  cancelDeploy: vi.fn().mockResolvedValue(null),
  pause: vi.fn(),
  resume: vi.fn(),
  getStatus: vi.fn(),
  getLive: vi.fn(),
  getRunTail: vi.fn(),
  openStream: vi.fn(),
  openFunctionLogs: vi.fn(),
  deployEventsPath: (id: string) => `/deploys/${id}/events`,
  liveStreamPath: () => "/live/stream",
  getSettings: vi.fn(),
  updateSettings: vi.fn(),
  getConfigStatus: vi.fn().mockResolvedValue({ config: {}, secrets: {} }),
  getRuns: vi.fn().mockResolvedValue({ runs: [] }),
  getRun: vi.fn(),
  getStats: vi.fn().mockResolvedValue([]),
  getDailyStats: vi.fn().mockResolvedValue({ runsRetentionDays: 7, items: [] }),
  getStatsSummary: vi.fn().mockResolvedValue(null),
  getPodStats: vi.fn().mockResolvedValue(null),
  getUptime: vi.fn().mockResolvedValue(null),
  getPod: vi.fn(),
  getPodEvents: vi.fn().mockResolvedValue({ items: [], totalCount: 0 }),
  getAudit: vi.fn().mockResolvedValue({ items: [], totalCount: 0 }),
  searchPackages: vi.fn(),
  getPackageVersions: vi.fn(),
  callFunction: vi.fn(),
});

export const settingsFixture = (patch: Partial<IFunctionAppSettings> = {}): IFunctionAppSettings => ({
  tenantId: "t1",
  version: 1,
  config: {},
  secretNames: [],
  pausedFunctions: [],
  webSocketsEnabled: true,
  workflowStepEnabled: true,
  deployedCommitId: null,
  previousCommitId: null,
  ...patch,
});

export const workspaceFixture = (patch: Partial<IWorkingCopy> = {}): IWorkingCopy => ({
  baseCommitId: "c1aaaaaaaa",
  headCommitId: "c1aaaaaaaa",
  version: 5,
  behind: false,
  files: [],
  conflicts: [],
  ...patch,
});

/** A text/event-stream body that sends the given events, then ends. */
export const sseBody = (events: { event: string; data: unknown }[]) => {
  const text = events.map((item) => `event: ${item.event}\ndata: ${JSON.stringify(item.data)}\n\n`).join("");
  return new ReadableStream<Uint8Array>({
    start(controller) {
      controller.enqueue(new TextEncoder().encode(text));
      controller.close();
    },
  });
};
