import { act, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it } from "vitest";
import { MemoryRouter } from "react-router";
import { useI18nStore } from "@seliseblocks/genesis-os/i18n";
import { useAppSettingsStore } from "@seliseblocks/genesis-os/store";
import MonitorCard from "@/modules/monitor/components/monitor/details/monitor-card";

// The old console rendered RepositoryCard here; that component was never routed and is not carried
// over, so the same check runs on a routed component (the monitor details card).
const renderCard = () =>
  render(
    <MemoryRouter>
      <MonitorCard
        url="https://svc.example.com"
        request
        emails={[]}
        alertRecipientsPath="/app/env-1/monitor/alert-recipients"
      />
    </MemoryRouter>,
  );

describe("text in a non-default language", () => {
  afterEach(() => {
    act(() => {
      useAppSettingsStore.getState().setSettings({ language: "en" });
      useI18nStore.setState({ remote: {} });
    });
  });

  it("shows English by default", () => {
    renderCard();
    expect(screen.getByText("General information")).toBeInTheDocument();
  });

  it("shows the remote text once it is registered for the selected language", () => {
    renderCard();
    act(() => {
      useI18nStore.getState().setRemote("xx", "monitor.monitors", {
        "MONITOR_CARD.GENERAL_INFORMATION": "[xx] General information",
      });
      useAppSettingsStore.getState().setSettings({ language: "xx" });
    });
    expect(screen.getByText("[xx] General information")).toBeInTheDocument();
    // A key without remote text falls back to the bundled English.
    expect(screen.getByText("Tagged Service")).toBeInTheDocument();
  });
});
