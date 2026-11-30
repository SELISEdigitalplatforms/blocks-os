import { expect, type Locator, type Page } from "@playwright/test";

/**
 * Sidebar nav + workspace widgets (Project/Environment).
 *
 * Used by every spec that runs against a project dashboard. Methods that
 * need an exact `name` take it as an argument so this class does not bake
 * in the assumption that "Overview" is always the right link.
 *
 * Drift from the repo merge (9f88f6e2, merged in PR #3 6e387ec2; suite moved in PR #30 3ca016a8): the
 * unified console has one shared sidebar where each area is a collapsible group (a plain button, no
 * aria-expanded). The logic pages (Schedules, Workflow, Functions, Proxy) are links inside the "Logic"
 * group, so they are only in the DOM once that group is open.
 */
export const LOGIC_GROUP_LINKS = ["Schedules", "Workflow", "Functions", "Proxy"] as const;

export class SidebarComponent {
  constructor(private readonly page: Page) {}

  /** The sidebar's own navigation (the first one; a page may add pagination navigations in main). */
  get nav(): Locator {
    return this.page.getByRole("navigation").first();
  }

  /** A collapsible area group button (e.g. "Logic", "Data"). */
  getGroup(name: string): Locator {
    return this.nav.getByRole("button", { name, exact: true });
  }

  /** Any sidebar link by accessible name (e.g. "Overview", "Workflow", "Schedules"). */
  getLink(name: string | RegExp): Locator {
    return this.nav.getByRole("link", { name }).first();
  }

  /** Open the group that holds `name` when it is a logic page link and not shown yet. */
  async revealLink(name: string | RegExp): Promise<Locator> {
    const link = this.getLink(name);
    const inLogicGroup = LOGIC_GROUP_LINKS.some((label) =>
      typeof name === "string" ? label === name : name.test(label),
    );
    if (inLogicGroup) {
      // Wait for the sidebar to render before reading whether the group is already open.
      const group = this.getGroup("Logic");
      await expect(group).toBeVisible({ timeout: 20_000 });
      if (!(await link.isVisible())) await group.click();
    }
    await expect(link).toBeVisible({ timeout: 10_000 });
    return link;
  }

  /** Assert that a sidebar link's href matches the given pattern. */
  async expectLinkHref(name: string | RegExp, pattern: RegExp): Promise<void> {
    const href = await (await this.revealLink(name)).getAttribute("href");
    expect(href ?? "").toMatch(pattern);
  }

  /** Click a sidebar link by accessible name (opening its area group first when needed). */
  async clickLink(name: string | RegExp): Promise<void> {
    await (await this.revealLink(name)).click();
  }

  // ---- Workspace widgets (sidebar section header + Project/Environment chips) ----

  /** "Workspace" paragraph in the desktop sidebar's section header. */
  get workspaceLabel(): Locator {
    return this.page.getByText("Workspace", { exact: true });
  }

  /** Sidebar container that wraps the Workspace label and its widgets. */
  get workspaceContainer(): Locator {
    return this.workspaceLabel.locator("xpath=ancestor::div[1]");
  }

  /** Disabled "Project …" widget in the sidebar. */
  get projectWidget(): Locator {
    return this.workspaceContainer.getByRole("button", { name: /^Project/ });
  }

  /** Disabled "Environment …" widget in the sidebar. */
  get environmentWidget(): Locator {
    return this.workspaceContainer.getByRole("button", { name: /^Environment/ });
  }

  async expectWorkspaceWidgetsDisabled(): Promise<void> {
    await expect(this.projectWidget).toBeVisible();
    await expect(this.environmentWidget).toBeVisible();
    await expect(this.projectWidget).toBeDisabled();
    await expect(this.environmentWidget).toBeDisabled();
  }

  async expectWorkspaceWidgetShowsProject(projectName: string): Promise<void> {
    await expect(this.projectWidget).toContainText(projectName);
  }
}
