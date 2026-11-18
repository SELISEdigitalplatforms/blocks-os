import { expect, type Page, type Response } from "@playwright/test";
import { test } from "../../support/test-base";
import { openEnvironment } from "../../support/navigation";
import { dismissSessionConflictIfPresent } from "../../support/session-conflict";
import { openDataGateway } from "../../support/open-data-gateway";
import { waitVisible } from "../../support/wait-visible";

type AnalyticsEntry =
  | { linkHidden: true }
  | { linkHidden: false; configurationSettled: Promise<Response | null> };

async function openAnalytics(page: Page): Promise<AnalyticsEntry> {
  await openDataGateway(page);
  // The "Analytics" section link renders only while the project's
  // analyticsConfiguration.enableAnalytics is on (data-gateway-sections.tsx).
  // Users reach the page through this link — report a hidden link and a
  // missing configuration response as the two different outcomes they are.
  const analyticsLink = page
    .locator('nav[aria-label="Data Gateway sections"]')
    .getByRole("link", { name: "Analytics" });
  const linkVisible = await analyticsLink
    .waitFor({ state: "visible", timeout: 8_000 })
    .then(
      () => true,
      () => false,
    );
  if (!linkVisible) {
    return { linkHidden: true };
  }
  // Arm BEFORE the click: the analytics page refetches the configuration on
  // mount (staleTime 0) and that response decides the entitlement gate.
  const configurationSettled = page
    .waitForResponse((resp) => resp.url().includes("/api/data/gateway-options"), {
      timeout: 20_000,
    })
    .catch(() => null);
  await analyticsLink.click();
  await expect(page).toHaveURL(/\/analytics/, { timeout: 30_000 });
  return { linkHidden: false, configurationSettled };
}

test.describe("flow: Data Gateway — Analytics page", () => {
  // Two tests: the Data Gateway sections run unconditionally, and the
  // Analytics entitlement gate skips on its own without dragging the rest
  // of the file into a "skipped" report.
  test("Data Gateway — Indexes & Access flow", async ({ page }) => {
    test.setTimeout(600_000);
    await page.setViewportSize({ width: 1440, height: 900 });
    await openEnvironment(page);
    await dismissSessionConflictIfPresent(page);

    // ------------------------------------------------------------------
    // Section A: Data Gateway — Indexes tab
    // ------------------------------------------------------------------
    await openDataGateway(page);
    const idxSchemaName = `dg_idx_${Date.now()}`;

    await test.step("Indexes: Create an Entity schema to host the index checks", async () => {
      // /data-gateway opens the schemas view now; the security table moved to
      // its own route, so wait on the explorer instead of the landing heading.
      await expect(page.getByPlaceholder("Search schemas…")).toBeVisible({
        timeout: 30_000,
      });
      const addButton = page.getByRole("button", { name: "Add Schema", exact: true }).first();
      if (await waitVisible(addButton, 5_000)) {
        await addButton.click();
        await expect(page.getByRole("heading", { name: "Add New Schema" })).toBeVisible({
          timeout: 30_000,
        });
        await page.getByLabel(/Schema name/).fill(idxSchemaName);
        await page.getByRole("button", { name: "Add" }).last().click();
        await expect(page.getByText("Schema added successfully").first()).toBeVisible({
          timeout: 15_000,
        });
      } else {
        const sidebarAdd = page.getByRole("button", { name: "Add", exact: true }).first();
        await sidebarAdd.click();
        await expect(page.getByRole("heading", { name: "Add New Schema" })).toBeVisible({
          timeout: 30_000,
        });
        await page.getByLabel(/Schema name/).fill(idxSchemaName);
        await page.getByRole("button", { name: "Add" }).last().click();
        await expect(page.getByText("Schema added successfully").first()).toBeVisible({
          timeout: 15_000,
        });
      }
      const sidebarItem = page.getByRole("button", { name: idxSchemaName }).first();
      await expect(sidebarItem).toBeVisible({ timeout: 15_000 });
      await sidebarItem.click();
      await expect(page.getByRole("heading", { name: idxSchemaName }).first()).toBeVisible({
        timeout: 30_000,
      });
    });

    await test.step("Indexes: tab shows the counter and either the list or the empty state", async () => {
      await page.getByRole("tab", { name: "Indexes" }).click();
      // UI copy: "{n} of 15 custom indexes"
      await expect(page.getByText(/of 15(?: custom)? indexes/i)).toBeVisible({
        timeout: 30_000,
      });
      // Empty custom list still shows the system ItemId(_id_) index (no Delete).
      const empty = page.getByText("No indexes yet", { exact: true });
      const customDelete = page.getByRole("button", { name: /Delete index / });
      const systemIndex = page.getByText("ItemId(_id_)", { exact: true });
      const systemBadge = page.getByText("System", { exact: true });
      await expect(
        empty.or(customDelete).or(systemIndex).or(systemBadge).first(),
      ).toBeVisible({ timeout: 30_000 });
    });

    await test.step("Indexes: Add-index form opens, requires a field, and cancels cleanly", async () => {
      const addIndex = page.getByRole("button", { name: "Add index" });
      await expect(addIndex).toBeVisible({ timeout: 15_000 });
      if (await addIndex.isDisabled().catch(() => false)) {
        // DTO schemas do not support indexes — documented UI state, nothing to exercise.
        await expect(page.getByText(/only supported on Entity/i).first()).toBeVisible();
        return;
      }
      await addIndex.click();
      await expect(page.getByText("Add index", { exact: true }).first()).toBeVisible({
        timeout: 10_000,
      });
      // Save stays disabled until a field is picked.
      await expect(page.getByRole("button", { name: "Save", exact: true })).toBeDisabled();
      await expect(page.getByRole("checkbox", { name: "Unique" })).toBeVisible();
      await page.getByRole("button", { name: "Cancel", exact: true }).first().click();
      await expect(page.getByText(/of 15(?: custom)? indexes/i)).toBeVisible({ timeout: 10_000 });
    });

    await test.step("Indexes: Delete the index-host schema to leave no residue", async () => {
      const moreOptions = page.getByRole("button", { name: "More options" });
      await expect(moreOptions).toBeVisible({ timeout: 15_000 });
      await moreOptions.click();
      await page.getByText("Delete schema", { exact: true }).click();
      await expect(page.getByRole("heading", { name: "Delete schema?" })).toBeVisible({
        timeout: 30_000,
      });
      await page.getByRole("button", { name: "Delete" }).click();
      await expect(page.getByText("Deleted successfully").first()).toBeVisible({
        timeout: 15_000,
      });
    });

    await openDataGateway(page);
    const secSchemaName = `dg_sec_${Date.now()}`;

    await test.step("Access: Create a schema to host the security checks", async () => {
      // /data-gateway opens the schemas view now; the security table moved to
      // its own route, so wait on the explorer instead of the landing heading.
      await expect(page.getByPlaceholder("Search schemas…")).toBeVisible({
        timeout: 30_000,
      });
      const addButton = page.getByRole("button", { name: "Add Schema", exact: true }).first();
      if (await waitVisible(addButton, 5_000)) {
        await addButton.click();
      } else {
        await page.getByRole("button", { name: "Add", exact: true }).first().click();
      }
      await expect(page.getByRole("heading", { name: "Add New Schema" })).toBeVisible({
        timeout: 30_000,
      });
      await page.getByLabel(/Schema name/).fill(secSchemaName);
      await page.getByRole("button", { name: "Add" }).last().click();
      await expect(page.getByText("Schema added successfully").first()).toBeVisible({
        timeout: 15_000,
      });
      await expect(page.getByRole("heading", { name: secSchemaName }).first()).toBeVisible({
        timeout: 30_000,
      });
    });

    await test.step("Access: Access Control pills open the access drawer when present", async () => {
      // Entity schemas show View/Create/Edit/Delete pills; Child schemas show References instead.
      const pill = page
        .getByRole("button", { name: /Logged-in users|Public|Custom|Inherited/ })
        .first();
      if (await waitVisible(pill, 5_000)) {
        await pill.click();
        const drawer = page.getByRole("dialog");
        await expect(drawer).toBeVisible({ timeout: 10_000 });
        await page.keyboard.press("Escape");
      }
    });

    await test.step("Access: RLS/CLS toggles round-trip behind confirmations when rendered", async () => {
      // NOTE: toggles are currently commented out in schema-structure-header and
      // schema-access-drawer — so this step passes gracefully when they are absent.
      for (const name of ["Toggle row level security", "Toggle column level security"]) {
        const toggle = page.getByRole("switch", { name });
        if (!(await waitVisible(toggle, 5_000))) continue;
        const initial = await toggle.getAttribute("aria-checked");
        await toggle.click();
        const dialog = page.getByRole("dialog");
        if (await waitVisible(dialog, 5_000)) {
          await page.getByRole("button", { name: "Cancel" }).click();
          await expect(dialog).toBeHidden({ timeout: 10_000 });
          await expect(toggle).toHaveAttribute("aria-checked", initial ?? "");
        }
      }
    });

    await test.step("Access: Child/nested field expansion round-trips when a child type exists", async () => {
      // Child rows render only for child-typed fields; expand/collapse is a graceful no-op otherwise.
      const expandButton = page.getByRole("button", { name: /Expand .* attributes/i }).first();
      if (await waitVisible(expandButton, 5_000)) {
        await expandButton.click();
        const collapseButton = page.getByRole("button", { name: /Collapse /i }).first();
        await expect(collapseButton).toBeVisible({ timeout: 10_000 });
        await collapseButton.click();
        await expect(
          page.getByRole("button", { name: /Expand .* attributes/i }).first(),
        ).toBeVisible({ timeout: 10_000 });
      }
    });

    await test.step("Access: Bulk Action menu lists Duplicate/Delete items in edit mode", async () => {
      const editButton = page.getByRole("button", { name: "Edit", exact: true });
      if (!(await waitVisible(editButton, 5_000))) return;
      await editButton.click();
      await expect(page.getByRole("button", { name: "Cancel", exact: true })).toBeVisible({
        timeout: 15_000,
      });
      const selectAll = page.getByRole("checkbox", { name: "Select all properties" });
      if (await waitVisible(selectAll, 5_000)) {
        await selectAll.click();
        const actionButton = page.getByRole("button", { name: "Action" });
        if (await waitVisible(actionButton, 5_000)) {
          await actionButton.click();
          await expect(page.getByRole("menuitem", { name: "Duplicate" })).toBeVisible({
            timeout: 10_000,
          });
          await expect(page.getByRole("menuitem", { name: "Delete" })).toBeVisible();
          await page.keyboard.press("Escape");
        }
      }
      await page.getByRole("button", { name: "Cancel", exact: true }).click();
    });

    await test.step("Access: Delete the security-host schema to leave no residue", async () => {
      const moreOptions = page.getByRole("button", { name: "More options" });
      await expect(moreOptions).toBeVisible({ timeout: 15_000 });
      await moreOptions.click();
      await page.getByText("Delete schema", { exact: true }).click();
      await expect(page.getByRole("heading", { name: "Delete schema?" })).toBeVisible({
        timeout: 30_000,
      });
      await page.getByRole("button", { name: "Delete" }).click();
      await expect(page.getByText("Deleted successfully").first()).toBeVisible({
        timeout: 15_000,
      });
    });
  });

  test("Analytics — tabs, bucket/date controls, filters and history", async ({ page }) => {
    test.setTimeout(480_000);
    await page.setViewportSize({ width: 1440, height: 900 });
    await openEnvironment(page);
    await dismissSessionConflictIfPresent(page);

    const analytics = await openAnalytics(page);
    test.skip(
      analytics.linkHidden,
      "Analytics section link is hidden — enableAnalytics is off for this project",
    );
    // test.skip threw above when hidden, so the link was visible here.
    const configurationSettled = analytics.linkHidden
      ? null
      : analytics.configurationSettled;

    // Preview projects often have enableAnalytics=false / expired validTill.
    // When gated, the page shows an overlay and aria-hides the tablist — assert
    // the entitlement message and end Section C (Indexes/Access already covered).
    let analyticsAccessible = true;
    await test.step("Analytics: landing opens (Traffic tabs or access-unavailable gate)", async () => {
      const unavailable = page.getByRole("heading", { name: "Analytics access unavailable" });
      const trafficTab = page.getByRole("tab", { name: "Traffic" });
      const analyticsLabel = page.getByText("Analytics", { exact: true }).first();
      await expect(unavailable.or(trafficTab).or(analyticsLabel).first()).toBeVisible({
        timeout: 30_000,
      });

      // The gate only renders once the configuration query resolves, which on
      // a loaded dev backend lands after the tabs — settle on that decision
      // before trusting the visible tabs as "granted". A response that never
      // arrives is an environment failure, not "analytics disabled".
      if (configurationSettled === null) {
        throw new Error(
          "Analytics configuration response did not arrive within 20s after opening /analytics",
        );
      }
      await configurationSettled;
      const gateAppeared = await unavailable
        .waitFor({ state: "visible", timeout: 5_000 })
        .then(() => true)
        .catch(() => false);
      if (gateAppeared) {
        await expect(
          page.getByText(/Analytics is not available for this project/i),
        ).toBeVisible();
        analyticsAccessible = false;
        return;
      }
      for (const tab of ["Traffic", "Performance", "Reliability", "Requests"]) {
        await expect(page.getByRole("tab", { name: tab })).toBeVisible({ timeout: 15_000 });
      }
      await expect(page.getByRole("tab", { name: "Traffic" })).toHaveAttribute(
        "data-state",
        "active",
      );
    });

    if (!analyticsAccessible) {
      return;
    }

    await test.step("Analytics: Default tab is explicit in the URL (?tab=traffic)", async () => {
      await expect(page).toHaveURL(/[?&]tab=traffic/, { timeout: 15_000 });
    });

    await test.step("Analytics: Traffic shows outcome, operations and coverage cards (or empty states)", async () => {
      const outcomes = page.getByText("Requests over time", { exact: true });
      const operations = page.getByText("Most frequent operations", { exact: true });
      const coverage = page.getByText("Schema coverage", { exact: true });
      await expect(outcomes.or(operations).or(coverage).first()).toBeVisible({ timeout: 30_000 });
      const emptyOrError = page.getByText(
        /No requests in this range|No schemas defined yet|Couldn't load/i,
      );
      await expect(outcomes.or(emptyOrError).first()).toBeVisible({ timeout: 30_000 });
    });

    await test.step("Analytics: Bucket-size control exists on bucketed tabs, date range on all tabs", async () => {
      await expect(page.getByRole("combobox", { name: "Bucket size" })).toBeVisible({
        timeout: 15_000,
      });
      await expect(page.getByRole("button", { name: /Date range/i })).toBeVisible({
        timeout: 15_000,
      });
      await expect(page.getByText(/Schema introspection requests are excluded/i)).toBeVisible();
    });

    await test.step("Analytics: Bucket size switches Daily/Hourly/Weekly and persists the selection", async () => {
      const bucket = page.getByRole("combobox", { name: "Bucket size" });
      await bucket.click();
      const hourly = page.getByRole("option", { name: "Hourly" });
      await expect(hourly).toBeVisible({ timeout: 10_000 });
      await hourly.click();
      await expect(bucket).toContainText(/Hourly/i);
      await bucket.click();
      await page.getByRole("option", { name: "Weekly" }).click();
      await expect(bucket).toContainText(/Weekly/i);
      await bucket.click();
      await page.getByRole("option", { name: "Daily" }).click();
      await expect(bucket).toContainText(/Daily/i);
    });

    await test.step("Analytics: Date-range filter opens a calendar popover and closes on Escape", async () => {
      const rangeButton = page.getByRole("button", { name: /Date range/i });
      await rangeButton.click();
      const gridOrDialog = page.getByRole("grid").or(page.locator('[role="dialog"]'));
      await expect(gridOrDialog.first()).toBeVisible({ timeout: 10_000 });
      await page.keyboard.press("Escape");
    });

    await test.step("Analytics: Performance tab shows latency, timing and transfer cards (or empty states)", async () => {
      await page.getByRole("tab", { name: "Performance" }).click();
      await expect(page).toHaveURL(/[?&]tab=performance/, { timeout: 15_000 });
      const latency = page.getByText("Response time", { exact: true });
      const timing = page.getByText("Where the time goes", { exact: true });
      const transfer = page.getByText("Data transfer", { exact: true });
      await expect(latency.or(timing).or(transfer).first()).toBeVisible({ timeout: 30_000 });
      const emptyOrError = page.getByText(/No requests in this range|Couldn't load/i);
      await expect(latency.or(emptyOrError).first()).toBeVisible({ timeout: 30_000 });
      await expect(page.getByRole("combobox", { name: "Bucket size" })).toBeVisible();
    });

    await test.step("Analytics: Reliability tab shows failures and error-rate cards (or empty states)", async () => {
      await page.getByRole("tab", { name: "Reliability" }).click();
      await expect(page).toHaveURL(/[?&]tab=reliability/, { timeout: 15_000 });
      const failures = page.getByText("Failures by reason", { exact: true });
      const errorRates = page.getByText("Error rates", { exact: true });
      await expect(failures.or(errorRates).first()).toBeVisible({ timeout: 30_000 });
      const emptyOrError = page.getByText(
        /No failed requests in this range|No requests in this range|Couldn't load/i,
      );
      await expect(failures.or(emptyOrError).first()).toBeVisible({ timeout: 30_000 });
      await expect(page.getByRole("combobox", { name: "Bucket size" })).toBeVisible();
    });

    await test.step("Analytics: Bucket size is hidden on Requests tab; introspection note is hidden too", async () => {
      await page.getByRole("tab", { name: "Requests" }).click();
      await expect(page).toHaveURL(/[?&]tab=requests/, { timeout: 15_000 });
      await expect(page.getByRole("combobox", { name: "Bucket size" })).toBeHidden({
        timeout: 10_000,
      });
      await expect(page.getByText(/Schema introspection requests are excluded/i)).toBeHidden({
        timeout: 10_000,
      });
    });

    await test.step("Analytics: Requests tab shows the history table or its empty state", async () => {
      const count = page.getByText(/^\d+ requests?$/);
      const headers = page.getByRole("columnheader", { name: "Time" });
      const empty = page.getByText(/No requests in this range|Couldn't load/i);
      await expect(count.or(headers).or(empty).first()).toBeVisible({ timeout: 30_000 });
    });

    await test.step("Analytics: Requests filters (type, status, code, reason) are visible and change the list", async () => {
      const typeFilter = page.getByRole("combobox", { name: "Operation type" });
      const statusFilter = page.getByRole("combobox", { name: "Response status" });
      const codeFilter = page.getByRole("combobox", { name: "Status code" });
      const reasonFilter = page.getByRole("combobox", { name: "Failure reason" });
      await expect(typeFilter).toBeVisible({ timeout: 15_000 });
      await expect(statusFilter).toBeVisible();
      await expect(codeFilter).toBeVisible();
      await expect(reasonFilter).toBeVisible();

      await typeFilter.click();
      await page.getByRole("option", { name: "Query" }).click();
      await expect(typeFilter).toContainText(/Query/i);
      await typeFilter.click();
      await page.getByRole("option", { name: "All types" }).click();
      await expect(typeFilter).toContainText(/All types/i);

      await statusFilter.click();
      await page.getByRole("option", { name: "Allowed" }).click();
      await expect(statusFilter).toContainText(/Allowed/i);
      await statusFilter.click();
      await page.getByRole("option", { name: "All statuses" }).click();
    });

    await test.step("Analytics: Requests sorting toggles Time ascending/descending via the column header", async () => {
      const sortButton = page.getByRole("button", { name: "Sort by Time" });
      if (await waitVisible(sortButton, 5_000)) {
        await sortButton.click();
        await expect(page.locator('th[aria-sort="ascending"]')).toBeVisible({ timeout: 10_000 });
        await sortButton.click();
        await expect(page.locator('th[aria-sort="descending"]')).toBeVisible({ timeout: 10_000 });
      }
    });

    await test.step("Analytics: Requests row opens the details sheet and closes via the X button", async () => {
      // Clickable data rows carry cursor-pointer; the "No requests in this range" empty row does not.
      const dataRow = page.locator("table tbody tr.cursor-pointer").first();
      if (await waitVisible(dataRow, 5_000)) {
        await dataRow.click();
        const sheet = page.locator('[role="dialog"]');
        await expect(sheet).toBeVisible({ timeout: 10_000 });
        const close = sheet.getByRole("button", { name: "Close details" });
        if (await waitVisible(close, 5_000)) {
          await close.click();
          await expect(sheet).toBeHidden({ timeout: 10_000 });
        } else {
          await page.keyboard.press("Escape");
        }
      }
    });

    await test.step("Analytics: Invalid ?tab= value repairs itself back to traffic", async () => {
      const url = new URL(page.url());
      url.searchParams.set("tab", "bogus-tab");
      await page.goto(url.toString(), { waitUntil: "domcontentloaded" });
      await expect(page).toHaveURL(/[?&]tab=traffic/, { timeout: 15_000 });
      await expect(page.getByRole("tab", { name: "Traffic" })).toHaveAttribute(
        "data-state",
        "active",
      );
    });
  });
});
