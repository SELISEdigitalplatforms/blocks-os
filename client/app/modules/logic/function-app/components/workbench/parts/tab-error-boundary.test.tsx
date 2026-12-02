import { afterEach, describe, expect, it, vi } from "vitest";
import { fireEvent, screen } from "@testing-library/react";
import { renderWithProviders } from "@/modules/logic/test-utils/test-providers/render";
import { TabErrorBoundary } from "@/modules/logic/function-app/components/workbench/parts/tab-error-boundary";

const failing = { current: true };

const Flaky = () => {
  if (failing.current) throw new Error("broken tab");
  return <p>tab content</p>;
};

describe("TabErrorBoundary", () => {
  afterEach(() => vi.restoreAllMocks());

  it("ABrokenTab_ShowsAMessage_AndTryAgainRendersItAgain", () => {
    vi.spyOn(console, "error").mockImplementation(() => undefined);
    failing.current = true;
    renderWithProviders(
      <div>
        <span>rest of the workbench</span>
        <TabErrorBoundary>
          <Flaky />
        </TabErrorBoundary>
      </div>,
    );
    expect(screen.getByRole("alert")).toHaveTextContent("This page could not open. Try again.");
    expect(screen.getByText("rest of the workbench")).toBeInTheDocument();

    failing.current = false;
    fireEvent.click(screen.getByRole("button", { name: "Try again" }));
    expect(screen.getByText("tab content")).toBeInTheDocument();
    expect(screen.queryByRole("alert")).toBeNull();
  });
});
