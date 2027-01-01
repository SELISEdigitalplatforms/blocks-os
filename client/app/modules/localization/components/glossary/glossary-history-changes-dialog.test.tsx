import { useState } from "react";
import { screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { describe, expect, it } from "vitest";

import { renderWithProviders } from "@/modules/localization/test-utils/render";
import type { IGlossaryHistoryEntry } from "@/modules/localization/models/glossary-history";
import GlossaryHistoryChangesDialog from "./glossary-history-changes-dialog";

const lookups = {
  languages: [
    { languageCode: "en-US", languageName: "English", isDefault: true },
    { languageCode: "de-DE", languageName: "German", isDefault: false },
  ] as never,
  modules: [{ itemId: "m1", moduleName: "Checkout" }] as never,
};

const entry = (changes: IGlossaryHistoryEntry["changes"]): IGlossaryHistoryEntry => ({
  itemId: "h1",
  glossaryId: "g1",
  glossaryName: "Workspace",
  action: "updated",
  source: "save",
  operationId: "op",
  userId: "u1",
  userName: "Dana Rai",
  createDate: "2026-12-12T09:41:00Z",
  versionBefore: 1,
  versionAfter: 2,
  moduleId: null,
  restoredFromId: null,
  affectedKeyCount: null,
  isRestorable: true,
  changes,
});

/** A "View changes" button that opens the dialog, as the History card and project page do. */
const Harness = ({ value }: { value: IGlossaryHistoryEntry }) => {
  const [open, setOpen] = useState<IGlossaryHistoryEntry | null>(null);
  return (
    <>
      <button type="button" onClick={() => setOpen(value)}>
        View changes
      </button>
      <GlossaryHistoryChangesDialog entry={open} lookups={lookups} onClose={() => setOpen(null)} />
    </>
  );
};

const openDialog = async (value: IGlossaryHistoryEntry) => {
  const user = userEvent.setup();
  renderWithProviders(<Harness value={value} />);
  await user.click(screen.getByRole("button", { name: "View changes" }));
  return { user, dialog: await screen.findByRole("dialog") };
};

const rowOf = (dialog: HTMLElement, label: string) =>
  within(dialog).getByRole("cell", { name: label }).closest("tr") as HTMLElement;

describe("GlossaryHistoryChangesDialog (SPEC41)", () => {
  it("H3 / Example 2: one row per change with the field label, before and after", async () => {
    const { dialog } = await openDialog(
      entry([
        { field: "translations.de-DE.value", before: ["Arbeitsplatz"], after: ["Arbeitsbereich"] },
        { field: "definition", before: ["Old"], after: ["New"] },
      ]),
    );
    expect(
      within(dialog)
        .getAllByRole("columnheader")
        .map((cell) => cell.textContent),
    ).toEqual(["Field", "Before", "After"]);
    const german = rowOf(dialog, "German translation");
    expect(within(german).getByText("Arbeitsplatz")).toBeInTheDocument();
    expect(within(german).getByText("Arbeitsbereich")).toBeInTheDocument();
    expect(within(rowOf(dialog, "Definition")).getByText("New")).toBeInTheDocument();
  });

  it("H3: list values are chips and an empty value is a dash read as 'empty'", async () => {
    const { dialog } = await openDialog(
      entry([{ field: "variants", before: [], after: ["Work space", "Work-space"] }]),
    );
    const row = rowOf(dialog, "Variants");
    const [, before, after] = within(row).getAllByRole("cell");
    expect(within(before).getByText("—")).toHaveAttribute("aria-hidden", "true");
    expect(within(before).getByText("empty")).toHaveClass("sr-only");
    expect(within(after).getByText("Work space")).toBeInTheDocument();
    expect(within(after).getByText("Work-space")).toBeInTheDocument();
  });

  it("H3: status and rule changes show their badges; booleans and scope read as words", async () => {
    const { dialog } = await openDialog(
      entry([
        { field: "rule", before: ["translate"], after: ["keep"] },
        { field: "status", before: ["draft"], after: ["approved"] },
        { field: "caseSensitive", before: ["false"], after: ["true"] },
        { field: "scope", before: ["false"], after: ["true"] },
      ]),
    );
    expect(within(rowOf(dialog, "Status")).getByText("Draft")).toBeInTheDocument();
    expect(within(rowOf(dialog, "Status")).getByText("Approved")).toBeInTheDocument();
    expect(within(rowOf(dialog, "Rule")).getByText("Keep")).toBeInTheDocument();
    expect(within(rowOf(dialog, "Case sensitive")).getByText("Yes")).toBeInTheDocument();
    expect(within(rowOf(dialog, "Scope")).getByText("Whole project")).toBeInTheDocument();
  });

  it("C9: an unknown culture shows its code and a deleted module shows its id", async () => {
    const { dialog } = await openDialog(
      entry([
        { field: "translations.xx-YY.forbiddenValues", before: [], after: ["bad"] },
        { field: "modules", before: ["m1"], after: ["m1", "gone-module"] },
      ]),
    );
    expect(within(dialog).getByText("xx-YY forbidden words")).toBeInTheDocument();
    const modules = rowOf(dialog, "Modules");
    expect(within(modules).getAllByText("Checkout")).toHaveLength(2);
    expect(within(modules).getByText("gone-module")).toBeInTheDocument();
  });

  it("Example 5: a deleted entry lists the last values with an empty After column", async () => {
    const { dialog } = await openDialog({
      ...entry([{ field: "name", before: ["Old term"], after: [] }]),
      action: "deleted",
      versionAfter: null,
    });
    const [, before, after] = within(rowOf(dialog, "Name")).getAllByRole("cell");
    expect(within(before).getByText("Old term")).toBeInTheDocument();
    expect(within(after).getByText("empty")).toBeInTheDocument();
  });

  it("C12: Escape closes the dialog and focus returns to View changes", async () => {
    const { user } = await openDialog(entry([{ field: "name", before: ["A"], after: ["B"] }]));
    await user.keyboard("{Escape}");
    await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());
    expect(screen.getByRole("button", { name: "View changes" })).toHaveFocus();
  });
  it("os#640: a 61 letter name in the description wraps at any letter, in full", async () => {
    const userName = "Ada Wolfeschlegelsteinhausenbergerdorffvoralternwarengewissenhaft";
    const { dialog } = await openDialog({
      ...entry([{ field: "definition", before: ["Old"], after: ["New"] }]),
      userName,
    });
    const description = within(dialog).getByText(
      (_, element) =>
        element?.tagName === "P" && (element.textContent ?? "").includes(`by ${userName} on `),
    );
    expect(description.className).toContain("wrap-anywhere");
    expect(description.className).not.toContain("break-words");
    expect(description.className).not.toContain("wrap-break-word");
  });
});
