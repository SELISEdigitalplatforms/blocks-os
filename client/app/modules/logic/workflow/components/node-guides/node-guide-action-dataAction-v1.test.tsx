import { render, screen } from "@testing-library/react";
import { describe, expect, it } from "vitest";
import { NodeGuideActionDataActionV1 } from "@/modules/logic/workflow/components/node-guides/node-guide-action-dataAction-v1";

describe("NodeGuideActionDataActionV1 (H13)", () => {
  it("explains GraphQL with the Raw Query switch, REST requests and the delegated token", () => {
    const { container } = render(<NodeGuideActionDataActionV1 />);

    expect(
      screen.getByText(/with GraphQL \(a Raw Query, or the guided collection fields with Raw Query Mode off\) or a REST request \(REST API\)/),
    ).toBeTruthy();
    expect(screen.getByText(/Choose a Mode: GraphQL \(the default\) or REST API\. For GraphQL, keep Raw Query Mode on/)).toBeTruthy();
    expect(
      screen.getByText(/For REST API, choose the Method, type the Path after the gateway address \(for example Orders/),
    ).toBeTruthy();
    expect(
      screen.getByText(/pasting a path with \?… moves its parameters into Query Parameters/),
    ).toBeTruthy();
    expect(
      screen.getByText(/turn Raw Query Mode off: select a Collection/),
    ).toBeTruthy();
    expect(screen.getByText(/REST API runs once for each input item/)).toBeTruthy();
    expect(screen.getByText(/soft unless Query Parameters has hardDelete=true/)).toBeTruthy();
    expect(screen.getByText(/A failed REST request gives one error item/)).toBeTruthy();

    const text = container.textContent ?? "";
    expect(text).toContain("the run's delegated token");
    expect(text).toContain("an item fails if the run has no delegated token");
    expect(text).not.toContain("caller's own token");
  });
});
