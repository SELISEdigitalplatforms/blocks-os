import { render, screen } from "@testing-library/react";
import { describe, expect, it } from "vitest";
import { NodeGuideActionDataActionV1 } from "@/modules/logic/workflow/components/node-guides/node-guide-action-dataAction-v1";

describe("NodeGuideActionDataActionV1 (H13)", () => {
  it("explains the three modes, REST requests and the delegated token", () => {
    const { container } = render(<NodeGuideActionDataActionV1 />);

    expect(
      screen.getByText(/with a GraphQL query \(Raw Query\) or a REST request \(REST API\)/),
    ).toBeTruthy();
    expect(screen.getByText(/Choose a Mode\. Raw Query \(GraphQL\) is the default/)).toBeTruthy();
    expect(
      screen.getByText(/For REST API, choose the Method, enter the Path after the gateway address/),
    ).toBeTruthy();
    expect(
      screen.getByText(/pasting a path with \?… moves its parameters into Query Parameters/),
    ).toBeTruthy();
    expect(
      screen.getByText(/Guided is a legacy mode, shown only for nodes already saved in it/),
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
