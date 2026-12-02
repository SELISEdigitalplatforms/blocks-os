import { expect, type Page, type Response } from "@playwright/test";
import { test } from "../../../support/test-base";
import { ensureAuthenticated } from "../../../support/login-helper";
import { buildProjectRouteUrl, gotoE2e } from "../../../support/navigation";
import { readOsProject } from "../../../support/os-project";

/**
 * Platform Admin, end to end on a deployed Api.
 *
 * Needs an account that is a member of the root project and holds the platform admin role there, which the shared
 * E2E accounts are not: set E2E_PLATFORM_ADMIN_ROOT_ITEM_ID (the root environment's item id) only for a run where the
 * account was given that access, or the whole file is skipped. The renew test also needs E2E_PLATFORM_ADMIN_RENEW=1:
 * it gives the shared E2E project's environments new token certificates.
 */
const rootItemId = process.env.E2E_PLATFORM_ADMIN_ROOT_ITEM_ID?.trim();
const renewEnabled = process.env.E2E_PLATFORM_ADMIN_RENEW === "1";

type MeBody = { isPlatformAdmin: boolean; canReadTenants: boolean; canRenewCertificates?: boolean };
type TenantRow = {
  tenantId: string;
  name?: string | null;
  tenantGroupId?: string | null;
  certificateExpiresAt?: string | null;
  certificateDaysRemaining?: number | null;
};
type ListBody = { isSuccess: boolean; totalCount: number; tenants: TenantRow[] };

const isMe = (r: Response) => r.url().includes("/api/os/PlatformAdmin/Me");
const isList = (r: Response) => r.url().includes("/api/os/PlatformAdminTenants/List");

async function openEnvironment(page: Page, itemId: string, route = "dashboard"): Promise<MeBody> {
  const me = page.waitForResponse((r) => isMe(r) && r.status() === 200, { timeout: 60_000 });
  await gotoE2e(page, buildProjectRouteUrl(itemId, route));
  await ensureAuthenticated(page);
  return (await (await me).json()) as MeBody;
}

function sharedProject() {
  const project = readOsProject();
  if (!project) throw new Error("fixtures/os-project.json is missing: run os-setup first.");
  return project;
}

test.describe("Platform Admin", () => {
  test.skip(
    !rootItemId,
    "E2E_PLATFORM_ADMIN_ROOT_ITEM_ID is not set (needs a root-project platform admin account)",
  );
  test.describe.configure({ mode: "serial" });

  test("a customer project shows no Platform Admin menu and sends a typed URL back to its dashboard", async ({
    page,
  }) => {
    const project = sharedProject();

    const me = await openEnvironment(page, project.itemId);
    expect(me.isPlatformAdmin).toBe(false);
    expect(me.canReadTenants).toBe(false);
    await expect(page.getByText("Platform Admin", { exact: true })).toHaveCount(0);

    await gotoE2e(page, buildProjectRouteUrl(project.itemId, "platform-admin/tenants"));
    await expect(page).toHaveURL(new RegExp(`/app/${project.itemId}/dashboard`), {
      timeout: 30_000,
    });
    await expect(page.getByRole("heading", { name: "All tenants" })).toHaveCount(0);
  });

  test("the root project shows the menu and lists every tenant with its certificate expiry, sortable", async ({
    page,
  }) => {
    const me = await openEnvironment(page, rootItemId!);
    expect(me).toMatchObject({ isPlatformAdmin: true, canReadTenants: true });

    await page.getByText("Platform Admin", { exact: true }).first().click();
    const firstPage = page.waitForResponse((r) => isList(r) && r.status() === 200, {
      timeout: 60_000,
    });
    const allTenants = page.getByText("All Tenants", { exact: true }).first();
    if (await allTenants.isVisible({ timeout: 3_000 }).catch(() => false)) await allTenants.click();
    await expect(page).toHaveURL(/\/platform-admin\/tenants/, { timeout: 30_000 });
    await expect(page.getByRole("heading", { name: "All tenants" })).toBeVisible({
      timeout: 30_000,
    });

    const firstResponse = await firstPage;
    const raw = await firstResponse.text();
    for (const secret of [
      "dbConnectionString",
      "tenantSalt",
      "jwtTokenParameters",
      "privateCertificatePassword",
    ]) {
      expect(raw.toLowerCase(), `the list never carries ${secret}`).not.toContain(
        secret.toLowerCase(),
      );
    }
    const body = JSON.parse(raw) as ListBody;
    expect(body.totalCount).toBeGreaterThan(1);
    expect(body.tenants.some((t) => t.certificateExpiresAt)).toBe(true);

    await expect(page.getByRole("columnheader", { name: /Certificate expires/ })).toBeVisible();
    await expect(page.getByRole("columnheader", { name: /Days left/ })).toBeVisible();

    const sorted = page.waitForResponse(
      (r) =>
        isList(r) &&
        r.url().includes("sortBy=CertificateExpiry") &&
        r.url().includes("descending=false"),
      { timeout: 30_000 },
    );
    await page.getByRole("button", { name: "Sort by Days left" }).click();
    const ascending = (await (await sorted).json()) as ListBody;
    const days = ascending.tenants
      .map((t) => t.certificateDaysRemaining)
      .filter((d): d is number => d != null);
    expect(days.length).toBeGreaterThan(0);
    expect([...days].sort((a, b) => a - b)).toEqual(days);
    await expect(
      page
        .getByRole("cell")
        .filter({ hasText: /\d+ days|Expired \d+ days ago/ })
        .first(),
    ).toBeVisible();
  });

  test("renews the shared project's certificates, and the project keeps working with tokens from the new key", async ({
    page,
  }) => {
    test.skip(!renewEnabled, "E2E_PLATFORM_ADMIN_RENEW=1 is not set");
    test.setTimeout(300_000);
    const project = sharedProject();

    const me = await openEnvironment(page, rootItemId!, "platform-admin/tenants");
    expect(me.canRenewCertificates).toBe(true);
    await expect(page.getByRole("heading", { name: "All tenants" })).toBeVisible({
      timeout: 30_000,
    });

    const searched = page.waitForResponse((r) => isList(r) && r.url().includes("search="), {
      timeout: 30_000,
    });
    await page
      .getByRole("textbox", { name: "Search by name or tenant ID" })
      .fill(project.projectName);
    const rows = ((await (await searched).json()) as ListBody).tenants.filter(
      (t) => t.tenantGroupId === project.tenantGroupId,
    );
    expect(rows.length, "the shared project's environments are in the list").toBeGreaterThan(0);

    for (const row of rows) {
      const label = row.name || row.tenantId;
      const renewed = page.waitForResponse(
        (r) => r.url().includes("/api/os/PlatformAdminTenants/RenewCertificate"),
        {
          timeout: 120_000,
        },
      );
      const reloaded = page.waitForResponse((r) => isList(r) && r.status() === 200, {
        timeout: 120_000,
      });
      // Several environments share the project name; the row's own id tells them apart.
      await page
        .getByRole("row")
        .filter({ hasText: row.tenantId })
        .getByRole("button", { name: `Renew certificate: ${label}` })
        .click();
      await expect(page.getByText(`Renew the token certificate of ${label}?`)).toBeVisible();
      await page.getByRole("button", { name: "Renew certificate", exact: true }).click();

      const response = await renewed;
      expect(response.status(), await response.text()).toBe(200);
      const result = (await response.json()) as {
        tenantId: string;
        certificateExpiresAt: string;
        certificateDaysRemaining: number;
      };
      expect(result.tenantId).toBe(row.tenantId);
      expect(new Date(result.certificateExpiresAt).getTime()).toBeGreaterThan(
        row.certificateExpiresAt ? new Date(row.certificateExpiresAt).getTime() : 0,
      );
      expect(result.certificateDaysRemaining).toBeGreaterThan(row.certificateDaysRemaining ?? -1);

      const after = ((await (await reloaded).json()) as ListBody).tenants.find(
        (t) => t.tenantId === row.tenantId,
      );
      expect(after?.certificateExpiresAt).toBe(result.certificateExpiresAt);
      await expect(page.getByText("Certificate renewed").first()).toBeVisible();
    }

    // A fresh impersonation token for the project is signed with the new private key, and every Api call it makes is
    // validated against the new public certificate. Any mismatch shows up as a 401.
    const failures: string[] = [];
    page.on("response", (r) => {
      if (r.url().includes("/api/") && r.status() === 401)
        failures.push(`${r.status()} ${r.url()}`);
    });
    const meAfter = await openEnvironment(page, project.itemId);
    expect(meAfter.isPlatformAdmin).toBe(false);
    // The users list is one POST to IAM's /api/iam/users: IAM validates the new token too.
    const usersLoaded = page.waitForResponse(
      (r) => /\/api\/iam\/users\b/.test(r.url()) && r.request().method() === "POST",
      {
        timeout: 60_000,
      },
    );
    await gotoE2e(page, buildProjectRouteUrl(project.itemId, "iam/user"));
    expect((await usersLoaded).status()).toBe(200);
    await expect(page.getByRole("heading", { name: "Users" })).toBeVisible({ timeout: 30_000 });
    await page.waitForTimeout(3_000);
    expect(failures, "no Api call of the renewed project was refused").toEqual([]);
  });
});
