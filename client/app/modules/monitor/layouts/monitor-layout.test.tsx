import { describe, it, expect } from "vitest";
import { render, screen } from "@testing-library/react";
import { MemoryRouter, Routes, Route } from "react-router";
import { MonitorLayout } from "@/modules/monitor/layouts/monitor-layout";

describe("MonitorLayout", () => {
  it("renders the nested route via Outlet", () => {
    render(
      <MemoryRouter initialEntries={["/x"]}>
        <Routes>
          <Route element={<MonitorLayout />}>
            <Route path="/x" element={<div>nested content</div>} />
          </Route>
        </Routes>
      </MemoryRouter>,
    );
    expect(screen.getByText("nested content")).toBeInTheDocument();
    expect(screen.getByRole("main")).toBeInTheDocument();
  });
});
