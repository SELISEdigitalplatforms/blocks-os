import { render, screen } from "@testing-library/react";
import { describe, expect, it, vi } from "vitest";
import { WithGrants } from "@/test-utils/test-providers/feature-access";
import { SettingsFormTabButtons } from "./settings-tab-actions";

const renderAs = (grants: string[]) =>
  render(
    <WithGrants grants={grants}>
      <SettingsFormTabButtons onReset={vi.fn()} onSave={vi.fn()} />
    </WithGrants>,
  );

describe("SettingsFormTabButtons access (SPEC37 H13)", () => {
  it("view only: no Reset or Save", () => {
    renderAs(["iam-settings::view"]);
    expect(screen.queryByRole("button")).toBeNull();
  });

  it("iam-settings::manage brings Reset and Save", () => {
    renderAs(["iam-settings::view", "iam-settings::manage"]);
    expect(screen.getByRole("button", { name: "Save" })).toBeTruthy();
    expect(screen.getByRole("button", { name: "Reset" })).toBeTruthy();
  });
});
