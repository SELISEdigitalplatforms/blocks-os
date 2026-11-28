import { type Locator, type Page, expect } from "@playwright/test";

/**
 * #55 (Data tab: edit and soft-delete a single record). The schema's Data tab with its row "⋯"
 * menu (record-row-menu.tsx: "Actions for row N", Edit / Delete with a reason line), the edit
 * drawer (record-edit-drawer.tsx: "Edit record", inputs labelled "<field> <type>", "System fields",
 * Save), the delete dialog (delete-record-dialog.tsx: "Delete this record?") and their toasts.
 */
export class DataTabRecordActions {
  constructor(private page: Page) {}

  dataTab(): Locator {
    return this.page.getByRole("tab", { name: "Data", exact: true });
  }

  async openDataTab(): Promise<void> {
    await this.dataTab().click();
    await expect(this.dataTab()).toHaveAttribute("data-state", "active");
  }

  viewToggle(view: "Table view" | "List view" | "JSON view"): Locator {
    return this.page.getByRole("button", { name: view, exact: true });
  }

  refreshButton(): Locator {
    return this.page.getByRole("button", { name: "Refresh data" });
  }

  table(): Locator {
    return this.page.locator("table:visible").last();
  }

  /** All row "⋯" triggers (table rows or list cards). */
  rowMenus(): Locator {
    return this.page.getByRole("button", { name: /^Actions for row \d+$/ });
  }

  /**
   * The table cell showing exactly `text`. Each value cell also holds a hover-only copy button, so
   * the cell's accessible name is "<value> Copy"; match the value's own text instead.
   */
  cell(text: string): Locator {
    return this.table()
      .getByRole("cell")
      .filter({ has: this.page.getByText(text, { exact: true }) });
  }

  /** The table row whose cell text is exactly `title`. */
  row(title: string): Locator {
    // `has` takes a locator relative to the row, so build the cell from the page, not the table.
    const cell = this.page
      .getByRole("cell")
      .filter({ has: this.page.getByText(title, { exact: true }) });
    return this.table().getByRole("row").filter({ has: cell });
  }

  rowMenu(title: string): Locator {
    return this.row(title).getByRole("button", { name: /^Actions for row \d+$/ });
  }

  menu(): Locator {
    return this.page.getByRole("menu");
  }

  editItem(): Locator {
    return this.menu().getByRole("menuitem", { name: "Edit" });
  }

  deleteItem(): Locator {
    return this.menu().getByRole("menuitem", { name: "Delete" });
  }

  async openMenu(title: string): Promise<void> {
    await this.rowMenu(title).click();
    await expect(this.menu()).toBeVisible({ timeout: 10_000 });
  }

  drawer(): Locator {
    return this.page.getByRole("dialog").filter({ hasText: "Edit record" });
  }

  /** A drawer input by its field name (its label is "<name> <type>"). */
  input(field: string): Locator {
    // By accessible name ("Title String"): the label's two spans carry no whitespace, so getByLabel's
    // text match sees "TitleString". A substring "<name> " (no RegExp from input, OpenGrep
    // detect-non-literal-regexp); the fixture's field names are not substrings of each other.
    const name = `${field} `;
    const drawer = this.drawer();
    return drawer
      .getByRole("textbox", { name })
      .or(drawer.getByRole("combobox", { name }))
      .or(drawer.getByRole("switch", { name }));
  }

  saveButton(): Locator {
    return this.drawer().getByRole("button", { name: "Save", exact: true });
  }

  deleteDialog(): Locator {
    return this.page.getByRole("dialog").filter({ hasText: "Delete this record?" });
  }

  /** Open toasts (TOAST_LIMIT 1); CSS, as an open dialog hides the viewport from role queries. */
  toast(text: string | RegExp): Locator {
    return this.page
      .locator("[role='region'][aria-label^='Notifications'] li[data-state='open']")
      .filter({ hasText: text });
  }

  pageIndicator(): Locator {
    return this.page.getByText(/^Page \d+ of \d+$/);
  }

  nextPage(): Locator {
    return this.page.getByRole("button", { name: "Next page" });
  }
}
