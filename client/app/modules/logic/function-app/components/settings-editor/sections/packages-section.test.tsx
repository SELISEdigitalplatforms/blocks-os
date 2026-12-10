import { beforeEach, describe, expect, it, vi } from "vitest";
import { fireEvent, screen, within } from "@testing-library/react";
import { renderWithProviders } from "@/modules/logic/test-utils/test-providers/render";

const list = vi.hoisted(() => ({
  state: {
    packages: { zod: "3.0.0", dayjs: "1.0.0" } as Record<string, string>,
    snapshot: new Map<string, string>([
      ["functions/a.ts", 'import { z } from "zod";\nimport pg from "pg";'],
      ["functions/b.ts", 'import { z } from "zod";'],
    ]),
    isSaving: false,
    adding: null as string | null,
    add: vi.fn(),
    addLatest: vi.fn(),
    setVersion: vi.fn(),
    remove: vi.fn(),
    replaceSdk: vi.fn(),
  },
}));
vi.mock("@/modules/logic/function-app/components/detail/packages-panel", () => ({ useAddLatestPackage: () => list.state }));
vi.mock("@/modules/logic/function-app/hooks/use-package-scan", () => ({ usePackageScan: () => ({ warningOf: () => null }) }));
vi.mock("@/modules/logic/function-app/hooks/use-packages", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@/modules/logic/function-app/hooks/use-packages")>()),
  usePackageSearch: () => ({ data: [], isFetching: false }),
}));
vi.mock("@/modules/logic/function-app/components/packages/version-picker", () => ({ VersionPicker: ({ installed }: { installed: string }) => <span>{installed}</span> }));

import { PackagesSection } from "@/modules/logic/function-app/components/settings-editor/sections/packages-section";

const rowOf = (name: string) => screen.getByText(name).closest(".se-pkg-row") as HTMLElement;

describe("PackagesSection (project)", () => {
  beforeEach(() => {
    list.state.add.mockClear();
    list.state.addLatest.mockClear();
    list.state.remove.mockClear();
  });

  it("ShowsUsedByFilesAndNotUsedYet", () => {
    renderWithProviders(<PackagesSection />);

    expect(within(rowOf("zod")).getByText("imported by a.ts, b.ts")).toBeInTheDocument();
    expect(within(rowOf("dayjs")).getByText("Not used yet")).toBeInTheDocument();
  });

  it("ImportThatIsNotAdded_ShowsAWarningWithAddPackage", () => {
    renderWithProviders(<PackagesSection />);

    expect(screen.getByText("pg")).toBeInTheDocument();
    fireEvent.click(screen.getByRole("button", { name: "Add pg" }));

    expect(list.state.addLatest).toHaveBeenCalledWith("pg");
  });

  it("UpdateToLatest_AndRemove_ARemoveIsOffWhileFilesImportIt", () => {
    renderWithProviders(<PackagesSection />);

    fireEvent.click(within(rowOf("dayjs")).getByRole("button", { name: "Update dayjs to the latest version" }));
    expect(list.state.addLatest).toHaveBeenCalledWith("dayjs");

    expect(within(rowOf("zod")).getByRole("button", { name: /Remove zod/ })).toBeDisabled();
    fireEvent.click(within(rowOf("dayjs")).getByRole("button", { name: /Remove dayjs/ }));
    expect(list.state.remove).toHaveBeenCalledWith("dayjs");
  });
});
