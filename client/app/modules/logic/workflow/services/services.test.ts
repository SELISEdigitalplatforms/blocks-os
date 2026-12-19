import { beforeEach, describe, expect, it, vi } from "vitest";

// A single shared HTTP-client double stands in for every service instance.
const http = vi.hoisted(() => {
  const make = () => ({
    get: vi.fn().mockResolvedValue({ ok: true }),
    post: vi.fn().mockResolvedValue({ ok: true }),
    put: vi.fn().mockResolvedValue({ ok: true }),
    delete: vi.fn().mockResolvedValue({ ok: true }),
  });
  return {
    logicService: make(),
    agentsService: make(),
    dataService: make(),
    iamService: make(),
  };
});

vi.mock("@/lib/http-client", () => ({
  api: { logic: http.logicService, data: http.dataService },
  externalClient: (name: string) => (name === "iam" ? http.iamService : http.agentsService),
}));

import { workflowService } from "@/modules/logic/workflow/services/workflow.service";
import { emailService } from "@/modules/logic/workflow/services/email.services";
import { agentService } from "@/modules/logic/workflow/services/agent.service";
import { dataService } from "@/modules/logic/workflow/services/data.service";
import { languageManagerService } from "@/modules/logic/workflow/services/language.manager.service";
import { authClientService, iamService } from "@/modules/logic/workflow/services/iam.service";

beforeEach(() => {
  vi.clearAllMocks();
});

describe("workflowService", () => {
  it("posts to GetAll for getWorkflows", async () => {
    await workflowService.getWorkflows({ page: 1 } as never);
    expect(http.logicService.post).toHaveBeenCalledWith(
      expect.stringContaining("/Workflow/GetAll"),
      { page: 1 },
    );
  });

  it("gets a workflow by id", async () => {
    await workflowService.getWorkflowById({ id: "w1" } as never);
    expect(http.logicService.get).toHaveBeenCalledWith(expect.stringContaining("WorkflowId=w1"));
  });

  it("creates, duplicates and updates workflows", async () => {
    await workflowService.createWorkflow({ a: 1 } as never);
    expect(http.logicService.post).toHaveBeenCalledWith(expect.stringContaining("/Create"), {
      a: 1,
    });
    await workflowService.duplicateWorkflow({ a: 1 } as never);
    expect(http.logicService.post).toHaveBeenCalledWith(expect.stringContaining("/Duplicate"), {
      a: 1,
    });
    await workflowService.updateWorkflow({ a: 1 } as never);
    expect(http.logicService.put).toHaveBeenCalledWith(expect.stringContaining("/Update"), {
      a: 1,
    });
  });

  it("deletes a workflow by id", async () => {
    await workflowService.deleteWorkflow({ id: "w2" } as never);
    expect(http.logicService.delete).toHaveBeenCalledWith(expect.stringContaining("id=w2"));
  });

  it("reads executions and a single execution", async () => {
    await workflowService.getWorkflowExecutions({ workflowId: "w1" } as never);
    const legacyUrl = http.logicService.get.mock.calls.at(-1)?.[0] as string;
    expect(legacyUrl).toContain("WorkflowId=w1");
    expect(legacyUrl).not.toContain("PageSize");
    await workflowService.getWorkflowExecutionById({
      executionId: "e1",
    } as never);
    expect(http.logicService.get).toHaveBeenCalledWith(expect.stringContaining("ExecutionId=e1"));
  });

  it("reads an execution's logs", async () => {
    await workflowService.getWorkflowExecutionLogs({ executionId: "e 1" });
    expect(http.logicService.get).toHaveBeenCalledWith(
      expect.stringMatching(/\/Workflow\/GetExecutionLogs\?ExecutionId=e\+1$/),
    );
  });

  it("sends paging cursors only when they are set", async () => {
    await workflowService.getWorkflowExecutions({
      workflowId: "w1",
      pageSize: 20,
      beforeId: "old",
    });
    const olderUrl = http.logicService.get.mock.calls.at(-1)?.[0] as string;
    expect(olderUrl).toContain("WorkflowId=w1");
    expect(olderUrl).toContain("PageSize=20");
    expect(olderUrl).toContain("BeforeId=old");
    expect(olderUrl).not.toContain("AfterId");

    await workflowService.getWorkflowExecutions({
      workflowId: "w1",
      pageSize: 20,
      afterId: "head",
      refreshIds: ["a", "b"],
    });
    const newerUrl = http.logicService.get.mock.calls.at(-1)?.[0] as string;
    expect(newerUrl).toContain("AfterId=head");
    expect(newerUrl).toContain("RefreshIds=a");
    expect(newerUrl).toContain("RefreshIds=b");
    expect(newerUrl).not.toContain("BeforeId");
  });

  it("covers version, publish, restore and listener endpoints", async () => {
    await workflowService.createWorkflowVersion({} as never);
    await workflowService.getWorkflowVersions({} as never);
    await workflowService.publishWorkflow({} as never);
    await workflowService.publishWorkflowNewVersion({} as never);
    await workflowService.unpublishWorkflow({} as never);
    await workflowService.restoreWorkflow({} as never);
    await workflowService.getWorkflowByVersion({} as never);
    await workflowService.updateWorkflowVersion({} as never);
    await workflowService.stepExecute({} as never);
    await workflowService.triggerListener({} as never);
    // 10 posts above, plus none of the gets
    expect(http.logicService.post).toHaveBeenCalledTimes(10);
  });

  it("posts a manual run to Workflow/ManualRun with the workflow and node ids", async () => {
    await workflowService.manualRun({ WorkflowId: "w1", NodeId: "n1" });
    expect(http.logicService.post).toHaveBeenCalledWith(
      expect.stringMatching(/\/Workflow\/ManualRun$/),
      { WorkflowId: "w1", NodeId: "n1" },
    );
  });

  it("6.9: export posts to Workflow/Export; import puts the file in storage, then previews and applies by file id", async () => {
    await workflowService.startExport({ workflowIds: ["w1"] });
    expect(http.logicService.post).toHaveBeenLastCalledWith(
      expect.stringMatching(/\/Workflow\/Export$/),
      { workflowIds: ["w1"] },
    );

    http.logicService.post.mockResolvedValueOnce({
      fileId: "f1",
      uploadUrl: "https://storage.example/u",
      headers: { "x-ms-blob-type": "BlockBlob" },
      fileVersionId: "v1",
    });
    const file = new File(["{}"], "wf.json", { type: "application/json" });
    const stored = await workflowService.imports.upload(file);
    expect(http.logicService.post).toHaveBeenLastCalledWith(
      expect.stringMatching(/\/Workflow\/ImportUploadUrl$/),
      { fileName: "wf.json", size: 2 },
    );
    expect(http.logicService.put).toHaveBeenLastCalledWith(
      "https://storage.example/u",
      file,
      { "Content-Type": "application/json", "x-ms-blob-type": "BlockBlob" },
      { skipBlocksKey: true, absoluteUrl: true, withCredentials: false },
    );
    expect(stored).toEqual({ fileId: "f1", fileVersionId: "v1" });

    await workflowService.imports.preview(stored);
    expect(http.logicService.post).toHaveBeenLastCalledWith(
      expect.stringMatching(/\/Workflow\/ImportPreview$/),
      stored,
    );
    const apply = { fileId: "f1", contentHash: "h1", rows: [] };
    await workflowService.imports.apply(apply);
    expect(http.logicService.post).toHaveBeenLastCalledWith(
      expect.stringMatching(/\/Workflow\/ImportApply$/),
      apply,
    );
  });

  it("C17: has no Workflow/Import call and no browser export builder", () => {
    const service = workflowService as unknown as Record<string, unknown>;
    expect(service.importWorkflow).toBeUndefined();
    expect(service.getPreSignedUrlForUpload).toBeUndefined();
    expect(service.uploadFileToPresignedUrl).toBeUndefined();
  });

  it("gets the last successful execution", async () => {
    await workflowService.getLastSuccessfulExecution({
      workflowId: "w9",
    } as never);
    expect(http.logicService.get).toHaveBeenCalledWith(expect.stringContaining("workflowId=w9"));
  });
});

describe("emailService", () => {
  it("fetches inbound-capable email configs with paging", async () => {
    http.logicService.get.mockResolvedValue([
      { itemId: "m1", name: "Inbox", isInbound: true, isDefault: true, provider: 0 },
    ]);
    const result = await emailService.fetchEmailConfigs(0, 50);
    expect(http.logicService.get).toHaveBeenCalledWith(expect.stringContaining("pageNumber=1"));
    expect(result).toEqual([
      { itemId: "m1", name: "Inbox", isInbound: true, isDefault: true, provider: 0 },
    ]);
  });

  it("returns an empty list when Mail/Gets is not an array", async () => {
    http.logicService.get.mockResolvedValue(null);
    await expect(emailService.fetchEmailConfigs(0, 50)).resolves.toEqual([]);
  });

  it("fetches email templates", async () => {
    await emailService.fetchEmailTemplates(0, 10, "", "Name", false, "", "");
    expect(http.logicService.get).toHaveBeenCalledWith(expect.stringContaining("pageSize=10"));
  });

  it("keeps page 0 as the first page of the legacy logic template list", async () => {
    // Story #373 Phase 3 H9: the workflow node's logic route stays 0-based; only the os routes page from 1.
    await emailService.fetchEmailTemplates(0, 100, "", "Name", false, "", "");
    expect(http.logicService.get).toHaveBeenCalledWith(
      expect.stringMatching(/\/template\/gets\?pageNumber=0&pageSize=100&/),
    );
  });
});

describe("agentService", () => {
  it("posts the agent query payload", async () => {
    await agentService.getAgents({
      limit: 10,
      offset: 0,
    });
    expect(http.agentsService.post).toHaveBeenCalled();
  });
});

describe("dataService", () => {
  it("gets the schema list", async () => {
    await dataService.getSchemaList({
      pageNo: 1,
      pageSize: 20,
      sortDescending: true,
      sortBy: "CreatedDate",
      keyword: "",
      schemaType: "",
    });
    expect(http.dataService.get).toHaveBeenCalledWith(expect.stringContaining("PageSize=20"));
  });

  it("gets schema details", async () => {
    await dataService.getSchemaDetails("id1");
    expect(http.dataService.get).toHaveBeenCalledWith(expect.stringContaining("id=id1"));
  });
});

describe("languageManagerService", () => {
  it("fetches languages for a project", async () => {
    await languageManagerService.fetchBlocksLanguages();
    expect(http.logicService.get).toHaveBeenCalledWith(expect.stringContaining("/Gets"));
  });
});

describe("authClientService", () => {
  it("gets client credentials for a project", async () => {
    await authClientService.clients.getClientCredentials();
    expect(http.iamService.get).toHaveBeenCalledWith(expect.stringContaining("client-credentials"));
  });
});

describe("iamService", () => {
  it("lists organizations via GET with paging", async () => {
    await iamService.getOrganizations({ page: 0, pageSize: 20 });
    expect(http.iamService.get).toHaveBeenCalledWith(
      expect.stringContaining("/api/iam/organizations?Page=0&PageSize=20"),
    );
  });

  // With no arguments getRoles/getPermissions keep their old fixed envelope (Proxy relies on it);
  // the webhook RBAC picker passes the typed search and a 20-item page.
  it("forwards the role search text and page", async () => {
    await iamService.getRoles({ search: "admin", page: 2, pageSize: 20 });
    expect(http.iamService.post).toHaveBeenCalledWith(
      expect.stringContaining("/api/iam/roles"),
      expect.objectContaining({ page: 2, pageSize: 20, filter: { search: "admin" } }),
    );
  });

  it("forwards the permission search text and page", async () => {
    await iamService.getPermissions({ search: "user", page: 1, pageSize: 20 });
    expect(http.iamService.post).toHaveBeenCalledWith(
      expect.stringContaining("/api/iam/permissions"),
      expect.objectContaining({
        page: 1,
        pageSize: 20,
        filter: { search: "user", isBuiltIn: "", resourceGroup: "" },
      }),
    );
  });

  it("lists roles via POST against the absolute IAM base url", async () => {
    await iamService.getRoles();
    expect(http.iamService.post).toHaveBeenCalledWith(
      expect.stringContaining("/api/iam/roles"),
      expect.objectContaining({
        page: 0,
        pageSize: 100,
        filter: { search: "" },
        sort: { property: "Name", isDescending: false },
      }),
    );
  });

  it("lists permissions via POST, honouring caller paging but not filtering", async () => {
    await iamService.getPermissions({ pageSize: 200 });
    expect(http.iamService.post).toHaveBeenCalledWith(
      expect.stringContaining("/api/iam/permissions"),
      expect.objectContaining({
        page: 0,
        pageSize: 200,
        filter: { search: "", isBuiltIn: "", resourceGroup: "" },
        sort: { property: "Name", isDescending: false },
      }),
    );
  });
});
