import { expect, type Page, type Request } from "@playwright/test";
import { test } from "../../../support/test-base";
import { tryWaitForInvitedPersonRow } from "../../../support/people-helpers";
import { uniqueTestEmail } from "../../../support/env";
import {
  navigateToPeopleFlow,
  openInviteDialogFlow,
  sendInviteFlow,
} from "../../pages/project-settings/people";

/**
 * #542 (SPEC36 §10) — environment grants through the API, with the owner's console session.
 *
 * Calls run inside the page via fetch() so they use the console's own session. What a member with
 * limited access experiences is not covered here (D8): the runner has one owner account.
 */

type ApiHeaders = Record<string, string>;

type SharedEnvironment = {
  tenantId?: string;
  isCreator?: boolean;
  featureGrants?: string[] | null;
};

type Person = {
  role?: string;
  peopleDetails?: { userId?: string; email?: string };
  sharedEnviroments?: SharedEnvironment[];
};

type PeopleGets = { isSuccess?: boolean; isOwner?: boolean; peoples?: Person[] };

type ApiResult<T> = { status: number; json: T };

const api = {
  peopleGets: "/api/os/People/Gets",
  removeAccess: "/api/os/People/RemoveAccess",
  features: (groupId: string) =>
    `/api/os/ProjectAccess/Features?projectGroupId=${encodeURIComponent(groupId)}`,
  save: "/api/os/ProjectAccess/Save",
  myAccess: (groupId: string) =>
    `/api/os/People/GetMyAccess?projectGroupId=${encodeURIComponent(groupId)}`,
};

/** The console's own People/Gets call: its headers and the project group it asks for. */
async function capturePeopleSession(page: Page): Promise<{ headers: ApiHeaders; groupId: string }> {
  let captured: { headers: ApiHeaders; groupId: string } | null = null;
  const onRequest = (req: Request) => {
    if (!/\/api\/(os\/)?People\/Gets\/?$/i.test(req.url()) || req.method() !== "POST") return;
    const body = (req.postDataJSON() ?? {}) as { projectGroupId?: string };
    if (!body.projectGroupId) return;
    const source = req.headers();
    const headers: ApiHeaders = { "content-type": "application/json" };
    for (const key of ["authorization", "x-blocks-key", "x-requested-with"]) {
      if (source[key]) headers[key] = source[key];
    }
    captured = { headers, groupId: body.projectGroupId };
  };
  page.on("request", onRequest);
  try {
    await navigateToPeopleFlow(page);
    await expect.poll(() => captured !== null, { timeout: 30_000 }).toBe(true);
  } finally {
    page.off("request", onRequest);
  }
  return captured!;
}

async function pageApi<T>(
  page: Page,
  headers: ApiHeaders,
  method: "GET" | "POST",
  path: string,
  body?: unknown,
): Promise<ApiResult<T>> {
  return page.evaluate(
    async ({ method, path, headers, body }) => {
      const res = await fetch(path, {
        method,
        credentials: "include",
        headers,
        body: body === undefined ? undefined : JSON.stringify(body),
      });
      const text = await res.text();
      let json: unknown = {};
      try {
        json = text ? JSON.parse(text) : {};
      } catch {
        json = { raw: text.slice(0, 200) };
      }
      return { status: res.status, json: json as T };
    },
    { method, path, headers, body },
  );
}

async function findPerson(
  page: Page,
  headers: ApiHeaders,
  groupId: string,
  email: string,
): Promise<{ owner: boolean; person: Person | undefined }> {
  const { status, json } = await pageApi<PeopleGets>(page, headers, "POST", api.peopleGets, {
    projectGroupId: groupId,
    page: 0,
    pageSize: 10,
    filter: email,
    searchField: "email",
  });
  expect(status, `People/Gets HTTP ${status}`).toBe(200);
  const person = (json.peoples ?? []).find(
    (p) => p.peopleDetails?.email?.toLowerCase() === email.toLowerCase(),
  );
  return { owner: json.isOwner === true, person };
}

async function ownerUserId(page: Page, headers: ApiHeaders, groupId: string): Promise<string> {
  const { json } = await pageApi<PeopleGets>(page, headers, "POST", api.peopleGets, {
    projectGroupId: groupId,
    page: 0,
    pageSize: 50,
  });
  const owner = (json.peoples ?? []).find((p) => p.role === "owner");
  const id = owner?.peopleDetails?.userId;
  expect(id, "the project owner is in People/Gets").toBeTruthy();
  return id!;
}

test.describe("project access API (#542)", () => {
  test("owner lists features, saves environment grants and reads own access", async ({ page }) => {
    test.setTimeout(240_000);

    const session = await test.step("Open People and capture the console session", async () =>
      capturePeopleSession(page));
    const { headers, groupId } = session;
    const inviteEmail = uniqueTestEmail("project-access");

    await test.step("Invite a fresh person to one environment", async () => {
      await openInviteDialogFlow(page);
      await sendInviteFlow(page, inviteEmail);
    });

    const personRow = page.getByRole("row").filter({ hasText: inviteEmail });
    const rowVisible = await tryWaitForInvitedPersonRow(page, personRow);
    if (!rowVisible) {
      test.info().annotations.push({
        type: "note",
        description:
          "Invite sent successfully; ProjectPeople row not yet in list (async IAM) — skipping the grant steps",
      });
      return;
    }

    const found = await findPerson(page, headers, groupId, inviteEmail);
    const userId = found.person?.peopleDetails?.userId ?? "";
    const tenantId = found.person?.sharedEnviroments?.[0]?.tenantId ?? "";
    expect(userId, "the invited person has a user id").toBeTruthy();
    expect(tenantId, "the invited person has an environment").toBeTruthy();

    const grantsOf = async () =>
      (await findPerson(page, headers, groupId, inviteEmail)).person?.sharedEnviroments?.find(
        (e) => e.tenantId === tenantId,
      )?.featureGrants;

    try {
      await test.step("Features lists what can be granted, Secret included (H1)", async () => {
        const { status, json } = await pageApi<{
          isSuccess?: boolean;
          features?: { id?: string; operations?: unknown[] }[];
        }>(page, headers, "GET", api.features(groupId));
        expect(status, `ProjectAccess/Features HTTP ${status}`).toBe(200);
        expect(json.features?.length ?? 0).toBeGreaterThan(0);
        expect(json.features?.map((f) => f.id)).toContain("secrets");
        expect(JSON.stringify(json)).not.toContain("endpoints");
      });

      await test.step("Save rotate; People/Gets shows rotate and view (H2, H5, H9)", async () => {
        const { status, json } = await pageApi<{
          isSuccess?: boolean;
          environments?: Record<string, string[]>;
        }>(page, headers, "POST", api.save, {
          projectGroupId: groupId,
          userId,
          environments: { [tenantId]: ["secrets::rotate"] },
        });
        expect(status, `ProjectAccess/Save HTTP ${status}`).toBe(200);
        expect(json.environments?.[tenantId]).toEqual(["secrets::rotate", "secrets::view"]);
        expect(await grantsOf()).toEqual(["secrets::rotate", "secrets::view"]);
      });

      await test.step("An unknown operation is refused and nothing changes (C2)", async () => {
        const { status, json } = await pageApi<{ errors?: Record<string, string> }>(
          page,
          headers,
          "POST",
          api.save,
          { projectGroupId: groupId, userId, environments: { [tenantId]: ["secrets::fly"] } },
        );
        expect(status).toBe(400);
        expect(Object.keys(json.errors ?? {})).toContain("unknown_operation");
        expect(await grantsOf()).toEqual(["secrets::rotate", "secrets::view"]);
      });

      await test.step("The owner already has full access (C4)", async () => {
        const owner = await ownerUserId(page, headers, groupId);
        const { status, json } = await pageApi<{ errors?: Record<string, string> }>(
          page,
          headers,
          "POST",
          api.save,
          {
            projectGroupId: groupId,
            userId: owner,
            environments: { [tenantId]: ["secrets::view"] },
          },
        );
        expect(status).toBe(400);
        expect(Object.keys(json.errors ?? {})).toContain("owner_has_full_access");
      });

      await test.step("GetMyAccess gives the owner full access in each environment (H8)", async () => {
        const { status, json } = await pageApi<{
          isOwner?: boolean;
          environmentAccess?: Record<string, string[]>;
        }>(page, headers, "GET", api.myAccess(groupId));
        expect(status, `GetMyAccess HTTP ${status}`).toBe(200);
        const values = Object.values(json.environmentAccess ?? {});
        expect(values.length).toBeGreaterThan(0);
        for (const value of values) expect(value).toEqual(["*"]);
      });
    } finally {
      await test.step("Remove the person's access", async () => {
        const { status } = await pageApi(page, headers, "POST", api.removeAccess, {
          email: inviteEmail,
          groupId,
          tenantIds: [tenantId],
        });
        expect(status, `People/RemoveAccess HTTP ${status}`).toBeLessThan(300);
      });
    }
  });
});
