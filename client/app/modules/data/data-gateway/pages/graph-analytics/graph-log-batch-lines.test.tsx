import { render, screen, within } from "@testing-library/react";
import { describe, expect, it } from "vitest";

import en from "@/modules/data/i18n/data.gateway.analytics.en.json";
import type { IGraphLogBatch } from "@/modules/data/data-gateway/models/graph-log-history";
import {
  GraphLogBatchLines,
  MAX_BATCH_LINES,
} from "@/modules/data/data-gateway/pages/graph-analytics/graph-log-batch-lines";

const BATCH: IGraphLogBatch = {
  atomic: true,
  outcome: "rolled_back",
  attempts: 1,
  operations: [
    { index: 0, id: "order", schema: "Order", op: "insert", status: "ROLLED_BACK", rowsAffected: 0 },
    { index: 1, id: "lines", schema: "OrderLine", op: "insert", status: "FAILED", rowsAffected: 0 },
    { index: 2, id: null, schema: "Customer", op: "update", status: "NOT_RUN", rowsAffected: 0 },
  ],
};

const rows = () => screen.getAllByRole("row").slice(1);

describe("GraphLogBatchLines", () => {
  it("shows the mode, the outcome and the headers", () => {
    render(<GraphLogBatchLines batch={BATCH} />);
    expect(screen.getByText("Mode")).toBeInTheDocument();
    expect(screen.getByText("All or nothing")).toBeInTheDocument();
    expect(screen.getByText("Outcome")).toBeInTheDocument();
    expect(screen.getByText("Rolled back")).toBeInTheDocument();
    expect(screen.getAllByRole("columnheader").map((h) => h.textContent)).toEqual([
      "#",
      "Id",
      "Schema",
      "Operation",
      "Status",
      "Rows",
    ]);
  });

  it("draws a line per operation; a missing id shows a dash", () => {
    render(<GraphLogBatchLines batch={BATCH} />);
    expect(rows().map((row) => within(row).getAllByRole("cell").map((cell) => cell.textContent))).toEqual([
      ["0", "order", "Order", "insert", "ROLLED_BACK", "0"],
      ["1", "lines", "OrderLine", "insert", "FAILED", "0"],
      ["2", "—", "Customer", "update", "NOT_RUN", "0"],
    ]);
  });

  it("shows a failed status as an error badge with its word, others as secondary", () => {
    render(
      <GraphLogBatchLines
        batch={{
          ...BATCH,
          operations: [
            ...BATCH.operations,
            { index: 3, schema: "Note", op: "insert", status: "DEPENDENCY_FAILED", rowsAffected: 0 },
            { index: 4, schema: "Note", op: "delete", status: "OK", rowsAffected: 7 },
          ],
        }}
      />,
    );
    const failed = screen.getByText("FAILED");
    const dependency = screen.getByText("DEPENDENCY_FAILED");
    const ok = screen.getByText("OK");
    const rolledBack = screen.getByText("ROLLED_BACK");
    expect(failed.className).toBe(dependency.className);
    expect(ok.className).toBe(rolledBack.className);
    expect(failed.className).not.toBe(ok.className);
    expect(within(rows()[4]).getAllByRole("cell")[5]).toHaveTextContent("7");
  });

  it("keeps ids and schemas wrapping inside a sideways-scrolling container", () => {
    const { container } = render(<GraphLogBatchLines batch={BATCH} />);
    const cells = within(rows()[0]).getAllByRole("cell");
    expect(cells[1]).toHaveClass("break-all");
    expect(cells[2]).toHaveClass("break-all");
    expect(container.querySelector("table")?.closest(".overflow-x-auto")).not.toBeNull();
  });

  it.each([
    ["committed", "Committed"],
    ["rolled_back", "Rolled back"],
    ["completed", "Completed"],
    ["partial", "Partly completed"],
    ["refused", "Refused"],
    ["unknown", "Unknown"],
  ] as const)("names the outcome %s as %s", (outcome, text) => {
    render(<GraphLogBatchLines batch={{ ...BATCH, outcome }} />);
    expect(screen.getByText(text)).toBeInTheDocument();
  });

  it("shows an outcome it does not know as sent, and a non-atomic mode", () => {
    render(<GraphLogBatchLines batch={{ ...BATCH, atomic: false, outcome: "later" as IGraphLogBatch["outcome"] }} />);
    expect(screen.getByText("later")).toBeInTheDocument();
    expect(screen.getByText("Each operation on its own")).toBeInTheDocument();
  });

  it("draws at most 100 lines, and none for a batch without operations", () => {
    const many = Array.from({ length: MAX_BATCH_LINES + 5 }, (_, index) => ({
      index,
      schema: "E",
      op: "insert",
      status: "OK" as const,
      rowsAffected: 1,
    }));
    const { unmount } = render(<GraphLogBatchLines batch={{ ...BATCH, operations: many }} />);
    expect(rows()).toHaveLength(MAX_BATCH_LINES);
    unmount();
    render(
      <GraphLogBatchLines batch={{ ...BATCH, operations: undefined as unknown as IGraphLogBatch["operations"] }} />,
    );
    expect(rows()).toHaveLength(0);
  });

  it("has an English text for every key it uses", () => {
    for (const key of [
      "MODE",
      "MODE_ATOMIC",
      "MODE_NOT_ATOMIC",
      "OUTCOME",
      "OUTCOME_COMMITTED",
      "OUTCOME_ROLLED_BACK",
      "OUTCOME_COMPLETED",
      "OUTCOME_PARTIAL",
      "OUTCOME_REFUSED",
      "OUTCOME_UNKNOWN",
      "INDEX",
      "ID",
      "SCHEMA",
      "OPERATION",
      "STATUS",
      "ROWS",
    ]) {
      expect(en).toHaveProperty([`GRAPH_LOG_BATCH_LINES.${key}`]);
    }
  });
});
