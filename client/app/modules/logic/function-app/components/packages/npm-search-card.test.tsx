import { beforeEach, describe, expect, it, vi } from "vitest";
import { fireEvent, screen } from "@testing-library/react";
import { renderWithProviders } from "@/modules/logic/test-utils/test-providers/render";
import { createServiceMock } from "@/modules/logic/function-app/test-utils/function-app-fixtures";

const service = vi.hoisted(() => ({ current: {} as ReturnType<typeof createServiceMock> }));
vi.mock("@/modules/logic/function-app/services/function-app.service", () => ({
  get functionAppService() {
    return service.current;
  },
}));

import { NpmSearchCard } from "@/modules/logic/function-app/components/packages/npm-search-card";
import { packageOfWhere } from "@/modules/logic/function-app/components/packages/installed-card";

const onAdd = vi.fn();
const SEARCH = "Search npm";

const type = (text: string) => fireEvent.change(screen.getByLabelText(SEARCH), { target: { value: text } });

describe("NpmSearchCard", () => {
  beforeEach(() => {
    onAdd.mockReset();
    service.current = createServiceMock();
  });

  it("shows the registry's refusal and searches again on retry", async () => {
    service.current.searchPackages
      .mockRejectedValueOnce({ status: 503, errors: { code: "FN_REGISTRY_ERROR", message: "The npm registry cannot be reached; try again shortly." } })
      .mockResolvedValueOnce([{ name: "dayjs", version: "1.11.13", description: null, license: "MIT", weeklyDownloads: 21_400_000, monthlyDownloads: null }]);
    renderWithProviders(<NpmSearchCard installed={{}} onAdd={onAdd} isSaving={false} />);
    type("date");

    expect(await screen.findByText("The npm registry cannot be reached; try again shortly.")).toBeVisible();
    fireEvent.click(screen.getByRole("button", { name: /retry/i }));
    expect(await screen.findByText("dayjs")).toBeVisible();
    expect(screen.getByText("MIT · 21.4M weekly downloads")).toBeVisible();
  });

  it("an installed package shows Added and cannot be added twice", async () => {
    service.current.searchPackages.mockResolvedValue([
      { name: "date-fns", version: "4.1.0", description: "dates", license: "MIT", weeklyDownloads: 1, monthlyDownloads: null },
    ]);
    renderWithProviders(<NpmSearchCard installed={{ "date-fns": "4.1.0" }} onAdd={onAdd} isSaving={false} />);
    type("date");

    expect(await screen.findByRole("button", { name: "Added" })).toBeDisabled();
  });

  it("does not search for one character", async () => {
    renderWithProviders(<NpmSearchCard installed={{}} onAdd={onAdd} isSaving={false} />);
    type("d");
    expect(await screen.findByText("Type at least 2 characters.")).toBeVisible();
    expect(service.current.searchPackages).not.toHaveBeenCalled();
  });

  it("an empty answer says nothing matched", async () => {
    service.current.searchPackages.mockResolvedValue([]);
    renderWithProviders(<NpmSearchCard installed={{}} onAdd={onAdd} isSaving={false} />);
    type("zzzz-nothing");
    expect(await screen.findByText("No package matches this search.")).toBeVisible();
  });
});

describe("blocked package finding", () => {
  it("names the package of a scoped or plain where", () => {
    expect(packageOfWhere("axios@1.6.0")).toBe("axios");
    expect(packageOfWhere("@aws-sdk/client-sqs@3.1.0")).toBe("@aws-sdk/client-sqs");
    expect(packageOfWhere("date-fn")).toBe("date-fn");
  });
});
