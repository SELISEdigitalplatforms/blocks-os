import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";

// Deliberately does NOT mock the http module: every call of the logic console must reach the Api at the path the old logic
// console called after `/api`, behind the area it belongs to: logic at `/api/logic/...`, os at `/api/os/...`, data at
// `/api/data/...`, and the external services (iam, agents) at the host named by their runtime key.
const fetchMock = vi.fn();

const lastRaw = (): string => {
  const [input] = fetchMock.mock.calls.at(-1) as [string | URL | Request];
  return String(input instanceof Request ? input.url : input);
};
const lastUrl = (): URL => new URL(lastRaw(), window.location.origin);
const lastMethod = (): string => {
  const [input, init] = fetchMock.mock.calls.at(-1) as [string | URL | Request, RequestInit | undefined];
  return (input instanceof Request ? input.method : (init?.method ?? "GET")).toUpperCase();
};

/** The service call may fail on the empty body the stub answers with; what is under test is the request it made. */
const request = async (call: () => Promise<unknown> | unknown) => {
  await Promise.resolve(call()).catch(() => undefined);
};

describe("logic console call urls", () => {
  beforeEach(() => {
    vi.resetModules();
    fetchMock.mockReset();
    fetchMock.mockImplementation(
      async () =>
        new Response(JSON.stringify({}), {
          status: 200,
          headers: { "content-type": "application/json" },
        }),
    );
    vi.stubGlobal("fetch", fetchMock);
  });

  afterEach(() => vi.unstubAllGlobals());

  describe("logic area: /api/logic/<old path after /api>, on the console's own origin", () => {
    type Case = { name: string; load: () => Promise<() => Promise<unknown> | unknown>; method: string; path: string };
    const cases: Case[] = [
      {
        name: "workflow.getWorkflowById",
        load: async () => {
          const { workflowService } = await import("@/modules/logic/workflow/services/workflow.service");
          return () => workflowService.getWorkflowById({ id: "wf-1" } as never);
        },
        method: "GET",
        path: "/api/logic/Workflow/Get",
      },
      {
        name: "schedule.getSchedules",
        load: async () => {
          const { scheduleService } = await import("@/modules/logic/scheduler/services/schedule.service");
          return () => scheduleService.getSchedules({} as never);
        },
        method: "POST",
        path: "/api/logic/Scheduler/GetSchedules",
      },
      {
        name: "functionApp.getSettings",
        load: async () => {
          const { functionAppService } = await import("@/modules/logic/function-app/services/function-app.service");
          return () => functionAppService.getSettings();
        },
        method: "GET",
        path: "/api/logic/functionapp/settings",
      },
      {
        name: "proxy.get",
        load: async () => {
          const { proxyService } = await import("@/modules/logic/proxy/services/proxy.service");
          return () => proxyService.get("p-1");
        },
        method: "GET",
        path: "/api/logic/Proxies/p-1",
      },
      {
        name: "actions.getForWorkflow",
        load: async () => {
          const { actionsService } = await import("@/modules/logic/actions/services/actions.service");
          return () => actionsService.getForWorkflow();
        },
        method: "GET",
        path: "/api/logic/Actions/GetForWorkflow",
      },
      {
        name: "secret.getAll",
        load: async () => {
          const { secretService } = await import("@/modules/logic/services/secret.service");
          return () => secretService.getAll({});
        },
        method: "GET",
        path: "/api/logic/Secret/GetAll",
      },
      {
        name: "email.fetchEmailConfigs",
        load: async () => {
          const { emailService } = await import("@/modules/logic/workflow/services/email.services");
          return () => emailService.fetchEmailConfigs(0, 10);
        },
        method: "GET",
        path: "/api/logic/Mail/Gets",
      },
      {
        name: "language.fetchBlocksLanguages",
        load: async () => {
          const { languageManagerService } = await import(
            "@/modules/logic/workflow/services/language.manager.service"
          );
          return () => languageManagerService.fetchBlocksLanguages();
        },
        method: "GET",
        path: "/api/logic/Language/Gets",
      },
    ];

    it.each(cases)("$name: $method $path", async ({ load, method, path }) => {
      const call = await load();
      await request(call);

      expect(lastMethod()).toBe(method);
      expect(lastUrl().pathname).toBe(path);
      expect(lastUrl().origin).toBe(window.location.origin);
    });
  });

  it("os area: the notification configurations are GET /api/os/Notification/Gets (was the os host's /api/Notification/Gets)", async () => {
    const { notificationConfigService } = await import(
      "@/modules/logic/workflow/services/notification-config.service"
    );
    await request(() => notificationConfigService.fetchConfigurations());

    expect(lastMethod()).toBe("GET");
    expect(lastUrl().pathname).toBe("/api/os/Notification/Gets");
    expect(lastUrl().origin).toBe(window.location.origin);
    expect(lastUrl().searchParams.get("PageSize")).toBe("0");
  });

  it("data area: the schema list is GET /api/data/schemas (was the data host's /api/schemas)", async () => {
    const { dataService } = await import("@/modules/logic/workflow/services/data.service");
    await request(() =>
      dataService.getSchemaList({
        keyword: "",
        pageSize: 10,
        pageNo: 1,
        sortDescending: true,
        sortBy: "name",
        schemaType: "all",
      } as never),
    );

    expect(lastMethod()).toBe("GET");
    expect(lastUrl().pathname).toBe("/api/data/schemas");
    expect(lastUrl().origin).toBe(window.location.origin);
    expect(lastUrl().searchParams.get("PageSize")).toBe("10");

    await request(() => dataService.getSchemaDetails("s-1"));
    expect(lastUrl().pathname).toBe("/api/data/schemas/get-by-id");
    expect(lastUrl().searchParams.get("id")).toBe("s-1");
  });

  describe("external services keep their own host", () => {
    afterEach(() => {
      const env = (window as unknown as { __BLOCKS_ENV__?: Record<string, string | undefined> }).__BLOCKS_ENV__;
      if (env) {
        delete env.BLOCKS_IAM_BASE_URL;
        delete env.BLOCKS_AGENTS_BASE_URL;
      }
    });

    const setEnv = (values: Record<string, string>) => {
      const w = window as unknown as { __BLOCKS_ENV__?: Record<string, string | undefined> };
      w.__BLOCKS_ENV__ = { ...w.__BLOCKS_ENV__, ...values };
    };

    it("iam: organizations are GET <BLOCKS_IAM_BASE_URL>/api/iam/organizations", async () => {
      setEnv({ BLOCKS_IAM_BASE_URL: "https://iam.test" });
      const { iamService } = await import("@/modules/logic/workflow/services/iam.service");
      await request(() => iamService.getOrganizations({ page: 1, pageSize: 5 }));

      expect(lastMethod()).toBe("GET");
      expect(lastUrl().origin).toBe("https://iam.test");
      expect(lastUrl().pathname).toBe("/api/iam/organizations");
      expect(lastUrl().searchParams.get("PageSize")).toBe("5");
    });

    it("iam: client credentials are GET <BLOCKS_IAM_BASE_URL>/api/auth/client-credentials", async () => {
      setEnv({ BLOCKS_IAM_BASE_URL: "https://iam.test" });
      const { authClientService } = await import("@/modules/logic/workflow/services/iam.service");
      await request(() => authClientService.clients.getClientCredentials());

      expect(lastUrl().origin).toBe("https://iam.test");
      expect(lastUrl().pathname).toBe("/api/auth/client-credentials");
    });

    it("agents: the agent query is POST <BLOCKS_AGENTS_BASE_URL>/api/agents/queries", async () => {
      setEnv({ BLOCKS_AGENTS_BASE_URL: "https://agents.test" });
      const { agentService } = await import("@/modules/logic/workflow/services/agent.service");
      await request(() => agentService.getAgents({} as never));

      expect(lastMethod()).toBe("POST");
      expect(lastUrl().origin).toBe("https://agents.test");
      expect(lastUrl().pathname).toBe("/api/agents/queries");
    });
  });
});
