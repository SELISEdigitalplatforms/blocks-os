import { render, screen } from "@testing-library/react";
import { describe, expect, it } from "vitest";
import { NodeGuideActionNotificationV2 } from "@/modules/logic/workflow/components/node-guides/node-guide-action-notification-v2";

describe("NodeGuideActionNotificationV2", () => {
  it("explains the fields, built-in configurations and the shared rate limit", () => {
    render(<NodeGuideActionNotificationV2 />);

    expect(screen.getByRole("heading", { name: "Send Notification action" })).toBeTruthy();
    expect(screen.getByText(/built-in configurations are marked/)).toBeTruthy();
    expect(screen.getByText(/Leave it empty for the default organization/)).toBeTruthy();
    expect(screen.getByText(/For All users and plain Targeted configurations they would be ignored/)).toBeTruthy();
    expect(screen.getByText(/a step cannot add or change them/)).toBeTruthy();
    expect(screen.getByText(/Optionally set a Response key and value/)).toBeTruthy();
    expect(screen.getByText(/Built-in configurations share that limit/)).toBeTruthy();
  });
});
