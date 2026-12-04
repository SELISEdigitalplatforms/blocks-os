import { expect, type Locator, type Page } from "@playwright/test";

/**
 * Shared ConfirmationModal used by:
 *   - Delete Schedule (title: "Delete Schedule", subtitle: "Are you sure…")
 *   - Delete Workflow (title: "Delete Workflow", subtitle: "Are you sure…")
 *   - Create-project OS wizard (title: "Delete this environment?")
 *
 * The underlying ConfirmationModal renders:
 *   <DialogTitle>…</DialogTitle>
 *   <DialogDescription>…</DialogDescription>
 *   <Button>Cancel</Button>   (default unless caller overrides)
 *   <Button>Yes</Button>      (default unless caller overrides)
 */
export class ConfirmationModalComponent {
  constructor(private readonly page: Page) {}

  /** Dialog <h2> by accessible name (e.g. "Delete Schedule"). */
  title(title: string): Locator {
    return this.page.getByRole("heading", { name: title });
  }

  /** Dialog subtitle text (e.g. "Are you sure you want to delete this schedule?"). */
  subtitle(text: string): Locator {
    return this.page.getByText(text);
  }

  /**
   * The open confirmation dialog. Its buttons are looked up inside it: on the unified console (repo merge,
   * 65937694) the page can hold another "Cancel" button, and the unscoped `.first()` clicked that one, so the
   * dialog never closed (drift-r2, schedules-flow "per-row Delete menu item opens the delete dialog (Cancel)").
   */
  get dialog(): Locator {
    return this.page.getByRole("dialog").or(this.page.getByRole("alertdialog")).last();
  }

  get cancelButton(): Locator {
    return this.dialog.getByRole("button", { name: "Cancel" }).first();
  }

  get confirmButton(): Locator {
    return this.dialog.getByRole("button", { name: "Yes" }).first();
  }

  async expectOpen(title: string, subtitleText?: string): Promise<void> {
    await expect(this.title(title)).toBeVisible({ timeout: 10_000 });
    if (subtitleText) {
      await expect(this.subtitle(subtitleText)).toBeVisible();
    }
  }

  async expectClosed(title: string, timeout = 5_000): Promise<void> {
    await expect(this.title(title)).not.toBeVisible({ timeout });
  }

  async clickCancel(): Promise<void> {
    // No `force`: the dialog slides and zooms in for 200 ms (ui-kits/dialog), and a forced click skips the
    // stable check, so it could land beside Cancel while the dialog moved and leave it open (flaky in
    // r1-full-baseline 2026-12-04 and drift-r2 2026-11-27; passed unchanged on rerun). A normal click waits
    // until Cancel is stable and receives the pointer.
    await this.cancelButton.click();
  }

  async clickConfirm(): Promise<void> {
    await this.confirmButton.click();
  }
}
