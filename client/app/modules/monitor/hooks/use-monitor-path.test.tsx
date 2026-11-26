import { renderHook } from "@testing-library/react";
import type { ReactNode } from "react";
import { MemoryRouter, Route, Routes } from "react-router";
import { describe, expect, it } from "vitest";
import { useMonitorPath } from "./use-monitor-path";

const at = (url: string) =>
  function AtUrl({ children }: { children: ReactNode }) {
    return (
      <MemoryRouter initialEntries={[url]}>
        <Routes>
          <Route path="/app/:itemId/monitor/*" element={children} />
        </Routes>
      </MemoryRouter>
    );
  };

describe("useMonitorPath", () => {
  it("builds paths under the environment's monitor area", () => {
    const { result } = renderHook(() => useMonitorPath(), {
      wrapper: at("/app/env-1/monitor/alert-recipients"),
    });

    expect(result.current("monitor/m-1")).toBe("/app/env-1/monitor/monitor/m-1");
    expect(result.current("alert-recipients")).toBe("/app/env-1/monitor/alert-recipients");
  });

  it("ignores a leading slash on the sub-path", () => {
    const { result } = renderHook(() => useMonitorPath(), { wrapper: at("/app/env-1/monitor") });

    expect(result.current("/alert-recipients")).toBe("/app/env-1/monitor/alert-recipients");
  });
});
