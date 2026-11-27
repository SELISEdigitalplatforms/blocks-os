import { act, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import { useAppSettingsStore, useI18nStore } from "@seliseblocks/genesis-os";
vi.mock("@blocks-idp/iam/hooks/use-grant-scope", () => import("@/test-utils/__mocks__/grant-scope.mock"));

vi.mock("@blocks-idp/iam/hooks/use-roles", () => ({
  useGetAssignableRoles: () => ({
    data: { data: [{ itemId: "r-member", slug: "member", name: "Member", description: "" }], totalCount: 1 },
    isLoading: false,
  }),
}));
vi.mock("@/components/filter-toolbar", () => ({
  FilterControls: { SearchInput: () => null },
}));

import { BulkRolesDialog } from "./bulk-roles-dialog";
import { UsersSelectionBanner } from "./users-selection-bar";

const MODULE = "os.idp.users";

const renderDialog = (mode: "add" | "remove", selectedCount: number) =>
  render(
    <BulkRolesDialog
      open
      mode={mode}
      projectKey="t1"
      organizationId="org-1"
      organizationLabel="Org One"
      selectedCount={selectedCount}
      heldRoleCounts={mode === "remove" ? { member: 1 } : null}
      isBusy={false}
      onOpenChange={vi.fn()}
      onContinue={vi.fn()}
    />,
  );

const setLanguage = (language: string) =>
  act(() => useAppSettingsStore.getState().setSettings({ language }));

describe("os.idp.users plural keys in a published language", () => {
  afterEach(() => {
    setLanguage("en");
  });

  it("C4: still uses a published bare-key translation when no _one/_other exists", () => {
    useI18nStore.getState().setRemote("xa", MODULE, {
      "BULK_ROLES_DIALOG.SUBTITLE_ADD": "[xa] {{count}} SUBTITLE_ADD",
      "USERS_SELECTION_BAR.PAGE_SELECTED": "[xa] {{count}} PAGE_SELECTED",
    });
    setLanguage("xa");

    renderDialog("add", 3);
    expect(screen.getByText("[xa] 3 SUBTITLE_ADD")).toBeTruthy();

    render(
      <UsersSelectionBanner
        pageSelectedCount={1}
        matchedTotal={5}
        isAllMatchingSelected={false}
        onSelectAllMatching={vi.fn()}
        onSelectPageOnly={vi.fn()}
        onClearSelection={vi.fn()}
      />,
    );
    expect(screen.getByText("[xa] 1 PAGE_SELECTED")).toBeTruthy();
  });

  it("H14: picks the published _one/_other variant from the language's plural rules", () => {
    useI18nStore.getState().setRemote("fr", MODULE, {
      "BULK_ROLES_DIALOG.SUBTITLE_REMOVE_one": "[fr-one] {{count}} SUBTITLE_REMOVE",
      "BULK_ROLES_DIALOG.SUBTITLE_REMOVE_other": "[fr-other] {{count}} SUBTITLE_REMOVE",
    });
    setLanguage("fr");

    // French puts 0 in the "one" category, unlike English.
    renderDialog("remove", 0);
    expect(screen.getByText("[fr-one] 0 SUBTITLE_REMOVE")).toBeTruthy();
  });

  it("C5: never renders a published bare HELD_BY with the new held/count values", () => {
    useI18nStore.getState().setRemote("xb", MODULE, {
      "BULK_ROLES_DIALOG.HELD_BY": "[xb] held {{count}} of {{total}}",
    });
    setLanguage("xb");

    renderDialog("remove", 8);
    expect(document.body.textContent).not.toContain("[xb]");
    // Not yet translated, so the English variant shows (A6).
    expect(screen.getByText("Held by 1 of the 8 selected users")).toBeTruthy();
  });

  it("C6: falls back to English when a published variant's placeholders differ", () => {
    useI18nStore.getState().setRemote("xc", MODULE, {
      "BULK_ROLES_DIALOG.HELD_BY_SELECTED_one": "[xc] {{total}} wrong placeholder",
      "BULK_ROLES_DIALOG.HELD_BY_SELECTED_other": "[xc] {{total}} wrong placeholder",
    });
    setLanguage("xc");

    renderDialog("remove", 1);
    expect(document.body.textContent).not.toContain("[xc]");
    expect(screen.getByText("Held by 1 of the 1 selected user")).toBeTruthy();
  });
});
