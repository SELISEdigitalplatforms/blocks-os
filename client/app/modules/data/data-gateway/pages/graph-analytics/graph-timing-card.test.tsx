import { act, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it } from "vitest";
import { useAppSettingsStore, useI18nStore } from "@seliseblocks/genesis-os";

import { GraphTimingCard } from "@/modules/data/data-gateway/pages/graph-analytics/graph-timing-card";

const TIMING = {
  averageTotal: 100,
  averagePolicy: 10,
  averageValidation: 5,
  averageDatabase: 60,
  averagePublish: 5,
  averageOther: 20,
};

const PHASES = [
  "DATABASE",
  "POLICY_CHECKS",
  "VALIDATION",
  "EVENT_PUBLISHING",
  "GATEWAY_TRANSPORT",
] as const;

const setLanguage = (language: string) =>
  act(() => useAppSettingsStore.getState().setSettings({ language }));

describe("GraphTimingCard", () => {
  afterEach(() => {
    setLanguage("en");
  });

  it("renders the five phases in English", () => {
    render(<GraphTimingCard timing={TIMING} isLoading={false} isError={false} />);
    for (const label of ["Database", "Policy checks", "Validation", "Event publishing", "Gateway & transport"]) {
      expect(screen.getByText(label)).toBeInTheDocument();
    }
  });

  it("re-labels the phases when the UI language switches (H3)", () => {
    useI18nStore.getState().setRemote(
      "xx",
      "data.gateway.analytics",
      Object.fromEntries(PHASES.map((k) => [`GRAPH_PHASE_BREAKDOWN.${k}`, `[xx] GRAPH_PHASE_BREAKDOWN.${k}`])),
    );
    render(<GraphTimingCard timing={TIMING} isLoading={false} isError={false} />);
    expect(screen.getByText("Database")).toBeInTheDocument();

    setLanguage("xx");

    for (const key of PHASES) {
      expect(screen.getByText(`[xx] GRAPH_PHASE_BREAKDOWN.${key}`)).toBeInTheDocument();
    }
    expect(screen.queryByText("Database")).not.toBeInTheDocument();
  });

  it("re-labels the phases when the published text arrives late (H5)", () => {
    setLanguage("yy");
    render(<GraphTimingCard timing={TIMING} isLoading={false} isError={false} />);
    expect(screen.getByText("Database")).toBeInTheDocument();

    act(() => {
      useI18nStore
        .getState()
        .setRemote("yy", "data.gateway.analytics", { "GRAPH_PHASE_BREAKDOWN.DATABASE": "[yy] Database" });
    });

    expect(screen.getByText("[yy] Database")).toBeInTheDocument();
  });
});
