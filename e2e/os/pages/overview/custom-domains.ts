import { type Locator, type Page, type Route, expect } from "@playwright/test";

/**
 * Stubs for the custom-domains flow (#330 §10). The runner cannot verify a real domain and the
 * shared project has no repository with custom domains, so the domain-dependent paths are stubbed
 * at the OS API boundary (spec A7): the repository list is fixture data, the project read is real
 * with its applications replaced by fixtures (so the checklist rows never depend on the shared
 * project's own domains), and the two writes answer per step while recording what the
 * console sent. Nothing reaches the server's write endpoints.
 */

export const ONE = "https://one.e2e.example.com";
export const TWO = "https://two.e2e.example.com";
const PLATFORM = "https://plat.dev.slsblx.com";
const PENDING = "https://pending.e2e.example.com";
const FIVE = ["a", "b", "c", "d", "e"].map((name) => `https://${name}.e2e.example.com`);

const fixtureApplications = [
  { domain: ONE, cookieDomain: "e2e.example.com", isDomainVerified: true, domainType: "Custom" },
  { domain: TWO, cookieDomain: "e2e.example.com", isDomainVerified: true, domainType: "Custom" },
  {
    domain: PLATFORM,
    cookieDomain: "slsblx.com",
    isDomainVerified: true,
    domainType: "PlatformSubdomain",
  },
  {
    domain: PENDING,
    cookieDomain: "e2e.example.com",
    isDomainVerified: false,
    domainType: "Custom",
  },
];

const repository = (name: string, domains: string[]) => ({
  itemId: `e2e-${name}`,
  repoName: `e2e/${name}`,
  repoUrl: `https://github.com/e2e/${name}`,
  defaultDeploymentUrl: `https://e2e-${name}.dev.slsblx.com`,
  customDeploymentUrl: domains[0] ?? null,
  customDeploymentUrls: domains,
  lastDeploymentDate: "2026-12-09T00:00:00",
});

const fixtureRepositories = [
  repository("none", []),
  repository("two", [ONE, TWO]),
  repository("five", FIVE),
];

type StubAnswer = Record<string, unknown>;

/** What the console sent to the stubbed writes, and what they answer next. */
export interface CustomDomainStubs {
  repoUpdates: StubAnswer[];
  projectUpdates: StubAnswer[];
  answerRepoUpdate: (answer: StubAnswer) => void;
  answerProjectUpdate: (answer: StubAnswer) => void;
}

const isApiCall = (route: Route) => ["fetch", "xhr"].includes(route.request().resourceType());

export async function stubCustomDomainsApi(page: Page): Promise<CustomDomainStubs> {
  let repoUpdateAnswer: StubAnswer = { isSuccess: true, statusCode: 200, errors: null };
  let projectUpdateAnswer: StubAnswer = { isSuccess: true, errors: null };
  const stubs: CustomDomainStubs = {
    repoUpdates: [],
    projectUpdates: [],
    answerRepoUpdate: (answer) => {
      repoUpdateAnswer = answer;
    },
    answerProjectUpdate: (answer) => {
      projectUpdateAnswer = answer;
    },
  };

  await page.route("**/Release/GetReposList**", async (route) => {
    if (!isApiCall(route)) return route.fallback();
    return route.fulfill({
      json: { isSuccess: true, errors: null, data: fixtureRepositories },
    });
  });

  // The real project, with its applications replaced by the fixtures: the steps count rows.
  await page.route(/\/api\/Project\/Get(\?.*)?$/, async (route) => {
    if (!isApiCall(route)) return route.fallback();
    try {
      const response = await route.fetch();
      const body = (await response.json()) as { data?: { applications?: unknown[] } };
      if (body.data) {
        body.data.applications = [...fixtureApplications];
      }
      return await route.fulfill({ response, json: body });
    } catch {
      // The page navigated away while the read was in flight; nothing waits for it.
      return undefined;
    }
  });

  await page.route("**/Release/UpdateRepoDomain**", async (route) => {
    stubs.repoUpdates.push(route.request().postDataJSON() as StubAnswer);
    return route.fulfill({ json: repoUpdateAnswer });
  });

  await page.route(/\/api\/Project\/UpdateProject(\?.*)?$/, async (route) => {
    stubs.projectUpdates.push(route.request().postDataJSON() as StubAnswer);
    return route.fulfill({ json: projectUpdateAnswer });
  });

  return stubs;
}

export const repositoriesSection = (page: Page) => page.locator("section#repositories");

export const repositoryRow = (page: Page, repoName: string): Locator =>
  repositoriesSection(page).getByRole("row").filter({ hasText: repoName });

export const customDomainsDialog = (page: Page) =>
  page.getByRole("dialog", { name: "Custom domains" });

/** A checklist row: the label that wraps the domain's checkbox. */
export const checklistRow = (page: Page, domain: string): Locator =>
  customDomainsDialog(page).locator("label").filter({ hasText: domain });

export const checklistBox = (page: Page, domain: string): Locator =>
  checklistRow(page, domain).getByRole("checkbox");

export async function openCustomDomainsDialog(page: Page, repoName: string, via: "set" | "edit") {
  const row = repositoryRow(page, repoName);
  await expect(row).toBeVisible({ timeout: 20000 });
  if (via === "set") await row.getByRole("button", { name: "Set" }).click();
  else await row.getByRole("button", { name: "Edit custom domains" }).click();
  await expect(customDomainsDialog(page)).toBeVisible();
}

/** The repository's custom-domain links, as their text. */
export async function customDomainLinks(row: Locator): Promise<string[]> {
  return row.getByRole("link").allTextContents();
}
