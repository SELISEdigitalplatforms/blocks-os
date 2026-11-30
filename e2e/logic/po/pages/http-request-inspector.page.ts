import { expect, type Locator, type Page } from "@playwright/test";
import { TopbarComponent } from "../components/topbar.component";
import { NodeInspectorPage } from "./node-inspector.page";

/**
 * HTTP Request node inspector (client node-schema-action-httpRequest-v1.ts, blocks-os-net-react#54) plus the editor's
 * publish actions the #54 spec needs (publish-workflow-action.tsx).
 *
 * Every form field renders `<label for={field.id}>` (form-field-renderer.tsx) and the control carries that id, so a
 * body editor is found by its field id: body (JSON), bodyText (Text/XML/HTML), bodyForm, bodyMultipart,
 * bodyBinaryFile, bodyBinaryBase64. All of them edit the one `body` key; only the selected type's editor renders.
 */
export type BodyEditorId =
  "body" | "bodyText" | "bodyForm" | "bodyMultipart" | "bodyBinaryFile" | "bodyBinaryBase64";

export class HttpRequestInspector {
  /** §4 Layout 1: the body types in order, with the editor each one shows (§4 Layout 2). */
  static readonly TYPES: ReadonlyArray<{ label: string; editor: BodyEditorId }> = [
    { label: "JSON", editor: "body" },
    { label: "Text", editor: "bodyText" },
    { label: "XML", editor: "bodyText" },
    { label: "HTML", editor: "bodyText" },
    { label: "Form URL-encoded", editor: "bodyForm" },
    { label: "Multipart form-data", editor: "bodyMultipart" },
    { label: "Binary file", editor: "bodyBinaryFile" },
    { label: "Binary base64", editor: "bodyBinaryBase64" },
  ];

  static readonly EDITORS: readonly BodyEditorId[] = [
    "body",
    "bodyText",
    "bodyForm",
    "bodyMultipart",
    "bodyBinaryFile",
    "bodyBinaryBase64",
  ];

  private readonly inspector: NodeInspectorPage;

  constructor(private readonly page: Page) {
    this.inspector = new NodeInspectorPage(page);
  }

  private get dialog(): Locator {
    return this.inspector.dialog;
  }

  /** "Send Body" switch (key `havebody`, field id `haveBody`). */
  get sendBodySwitch(): Locator {
    return this.dialog.locator("#haveBody");
  }

  /** "Body Content Type" select trigger. */
  get bodyTypeSelect(): Locator {
    return this.dialog.locator("#bodyContentType");
  }

  editorLabel(id: BodyEditorId): Locator {
    return this.dialog.locator(`label[for="${id}"]`);
  }

  async bodyTypeOptions(): Promise<string[]> {
    await this.bodyTypeSelect.click();
    const listbox = this.page.getByRole("listbox");
    await expect(listbox).toBeVisible();
    const labels = (await listbox.getByRole("option").allInnerTexts()).map((label) => label.trim());
    await this.page.keyboard.press("Escape");
    await expect(listbox).toBeHidden();
    return labels;
  }

  async chooseBodyType(label: string): Promise<void> {
    await this.bodyTypeSelect.click();
    await this.page.getByRole("option", { name: label, exact: true }).click();
    await expect(this.bodyTypeSelect).toContainText(label);
  }

  /** H2: exactly `id`'s editor is on screen. */
  async expectOnlyEditor(id: BodyEditorId): Promise<void> {
    await expect(this.editorLabel(id)).toBeVisible();
    for (const other of HttpRequestInspector.EDITORS) {
      if (other !== id) await expect(this.editorLabel(other)).toHaveCount(0);
    }
  }

  /** Form URL-encoded: "Add Field", then the first row's key (`bodyForm-key-0`) and value. */
  async addFormField(key: string, value: string): Promise<void> {
    await this.dialog.getByRole("button", { name: "Add Field", exact: true }).click();
    await this.dialog.locator("#bodyForm-key-0").fill(key);
    const valueInput = this.dialog.locator("#bodyForm-val-0");
    await valueInput.click();
    await this.page.keyboard.type(value);
  }

  /** Multipart rows' Key inputs (key-type-value-field.tsx: placeholder "Key"). */
  get multipartKeyInputs(): Locator {
    return this.editorLabel("bodyMultipart")
      .locator("xpath=../..")
      .getByPlaceholder("Key", { exact: true });
  }

  async setTheme(theme: "light" | "dark"): Promise<void> {
    const topbar = new TopbarComponent(this.page);
    if (theme === "dark") await topbar.switchToDark();
    else await topbar.switchToLight();
    await topbar.expectThemeApplied(theme);
  }

  // ---- Publish actions in the editor header (publish-workflow-action.tsx) ----------------

  /**
   * Publish the workflow open on `page`: the main "Publish" button opens either the "Publish workflow?" confirm
   * (never published, clean) or the named-version dialog "Publish workflow"; both confirm with "Publish".
   */
  async publishFromEditor(page: Page): Promise<void> {
    const main = page.getByRole("button", { name: /^(Publish|Published)$/ }).first();
    await expect(main).toBeVisible({ timeout: 30_000 });
    if ((await main.innerText()).trim() === "Published") return;
    await main.click();
    const dialog = page.getByRole("dialog").or(page.getByRole("alertdialog")).last();
    await expect(dialog).toBeVisible();
    await dialog.getByRole("button", { name: "Publish", exact: true }).click();
    await expect(page.getByRole("button", { name: "Published", exact: true }).first()).toBeVisible({
      timeout: 30_000,
    });
  }

  /** Header chevron "Open publish actions" → "Unpublish" → confirm. No-op when not published. */
  async unpublishFromEditor(page: Page): Promise<void> {
    // The publish actions live in the Editor tab's header only (the Executions tab has none: http54-r5 waited
    // there until the test timed out, leaving C scheduled).
    const editorTab = page.getByRole("tab", { name: "Editor" });
    if ((await editorTab.getAttribute("data-state")) !== "active") await editorTab.click();
    await page.getByRole("button", { name: "Open publish actions" }).click({ timeout: 30_000 });
    const item = page.getByRole("menuitem", { name: "Unpublish", exact: true });
    if (await item.isDisabled()) {
      await page.keyboard.press("Escape");
      return;
    }
    await item.click();
    const dialog = page.getByRole("dialog").or(page.getByRole("alertdialog")).last();
    await dialog.getByRole("button", { name: "Unpublish", exact: true }).click();
    await expect(page.getByText("Workflow successfully unpublished.").first()).toBeVisible({
      timeout: 30_000,
    });
  }
}
