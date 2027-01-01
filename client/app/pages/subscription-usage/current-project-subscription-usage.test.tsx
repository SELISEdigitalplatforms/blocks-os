import { render, screen } from "@testing-library/react";
import { MemoryRouter, Route, Routes } from "react-router";
import { beforeEach, describe, expect, it } from "vitest";
import { useProjectStore } from "@seliseblocks/genesis-os";
import { CurrentProjectSubscriptionUsage } from "./current-project-subscription-usage";

const renderAt = () =>
  render(
    <MemoryRouter initialEntries={["/app/project/subscription-usage"]}>
      <Routes>
        <Route path="/app/project/subscription-usage" element={<CurrentProjectSubscriptionUsage />} />
        <Route path="/app/project/:id/subscription-usage" element={<p>usage page</p>} />
        <Route path="/app/console" element={<p>console</p>} />
      </Routes>
    </MemoryRouter>,
  );

describe("CurrentProjectSubscriptionUsage", () => {
  beforeEach(() => useProjectStore.setState({ selectedTenantGroup: null, selectedProject: null, projects: [] }));

  it("opens the selected project's Subscription & usage page", () => {
    useProjectStore.setState({ selectedTenantGroup: "group-1" });
    renderAt();
    expect(screen.getByText("usage page")).toBeInTheDocument();
  });

  it("opens the console when no project is selected", () => {
    renderAt();
    expect(screen.getByText("console")).toBeInTheDocument();
  });
});
