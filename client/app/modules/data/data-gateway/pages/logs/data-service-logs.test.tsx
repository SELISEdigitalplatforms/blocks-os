import { render, screen } from "@testing-library/react";
import { describe, expect, it, vi } from "vitest";

const logsViewerProps = vi.fn();

vi.mock("@/components/breadcrumb/breadcrumb", () => ({
  default: ({
    breadcrumbIndex,
    customTitles,
  }: {
    breadcrumbIndex: number;
    customTitles?: Record<string, string | null>;
  }) => (
    <nav data-testid="breadcrumb" data-titles={JSON.stringify(customTitles)}>
      index:{breadcrumbIndex}
    </nav>
  ),
}));

vi.mock("@/modules/data/service-logs", () => ({
  LogsViewer: (props: {
    services: Array<{ label: string }>;
    predefinedQueries: string[];
  }) => {
    logsViewerProps(props);
    return (
      <div data-testid="logs-viewer">
        {props.services.map((s) => (
          <span key={s.label}>{s.label}</span>
        ))}
      </div>
    );
  },
}));

import { DataServiceLogs } from "@/modules/data/data-gateway/pages/logs/data-service-logs";

describe("DataServiceLogs", () => {
  it("renders the breadcrumb and logs viewer", () => {
    render(<DataServiceLogs />);
    expect(screen.getByTestId("breadcrumb")).toHaveTextContent("index:3");
    expect(screen.getByTestId("logs-viewer")).toBeInTheDocument();
  });

  it("passes the Data Gateway and Logs titles as props instead of writing the shared registry", async () => {
    const { BREADCRUMB_CUSTOM_TITLES } = await import("@/constants/breadcrumb-custom-title");
    render(<DataServiceLogs />);
    const titles = JSON.parse(screen.getByTestId("breadcrumb").dataset.titles ?? "{}");
    expect(Object.keys(titles)).toEqual(["/app/data-gateway", "/app/data-gateway/logs"]);
    expect(titles["/app/data-gateway/logs"]).toBeTruthy();
    expect(BREADCRUMB_CUSTOM_TITLES).not.toHaveProperty("/app/data-gateway/logs");
  });

  it("passes the Api and Worker services plus predefined queries", () => {
    render(<DataServiceLogs />);
    expect(screen.getByText("Api")).toBeInTheDocument();
    expect(screen.getByText("Worker")).toBeInTheDocument();

    const props = logsViewerProps.mock.calls.at(-1)![0];
    expect(props.services.map((s: { serviceName: string }) => s.serviceName)).toEqual([
      "blocks-data",
      "blocks-data-worker",
    ]);
    expect(props.predefinedQueries.length).toBeGreaterThan(0);
  });
});
