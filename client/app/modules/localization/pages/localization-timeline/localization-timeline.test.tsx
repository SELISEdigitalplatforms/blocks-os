import { fireEvent, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { beforeEach, describe, expect, it, vi } from "vitest";

import { renderWithProviders } from "@/modules/localization/test-utils/render";
import {
  useGetLocalizationTimeline,
  useGetTimelineByOperationId,
} from "@/modules/localization/hooks/use-language-manager";
import LocalizationTimeline from "./localization-timeline";

vi.mock("@/modules/localization/hooks/use-language-manager", () => ({
  useGetLocalizationTimeline: vi.fn(),
  useGetTimelineByOperationId: vi.fn(),
}));

const mockTimeline = vi.mocked(useGetLocalizationTimeline);
const mockByOp = vi.mocked(useGetTimelineByOperationId);

describe("language-module/localization-timeline", () => {
  beforeEach(() => {
    vi.clearAllMocks();
    mockByOp.mockReturnValue({ data: undefined, isLoading: false } as never);
  });

  it("should render skeletons while loading", () => {
    mockTimeline.mockReturnValue({ isLoading: true, data: undefined } as never);
    const { container } = renderWithProviders(<LocalizationTimeline />);
    expect(container.querySelectorAll(".animate-pulse").length).toBeGreaterThan(0);
  });

  it("should render an empty state", () => {
    mockTimeline.mockReturnValue({
      isLoading: false,
      data: { totalCount: 0, operations: [] },
    } as never);
    renderWithProviders(<LocalizationTimeline />);
    expect(screen.getByText("No history found")).toBeTruthy();
  });

  it("should map operation log types to descriptions", () => {
    mockTimeline.mockReturnValue({
      isLoading: false,
      data: {
        totalCount: 2,
        operations: [
          {
            operationId: "op1",
            logFrom: "TranslateAll",
            userName: "Alice",
            createDate: "2026-01-01T10:00:00Z",
            affectedKeysCount: 3,
          },
          {
            operationId: "op2",
            logFrom: "Published",
            userName: "Bob",
            createDate: "2026-01-02T10:00:00Z",
            affectedKeysCount: 1,
          },
        ],
      },
    } as never);
    renderWithProviders(<LocalizationTimeline />);
    expect(screen.getByText("Translate all by Alice")).toBeTruthy();
    expect(screen.getByText("Published by Bob")).toBeTruthy();
    // affectedKeysCount > 1 shows a badge.
    expect(screen.getByText("3 keys")).toBeTruthy();
  });

  it("should open the operation detail modal on row click", () => {
    mockTimeline.mockReturnValue({
      isLoading: false,
      data: {
        totalCount: 1,
        operations: [
          {
            operationId: "op1",
            logFrom: "Rollback",
            userName: "Alice",
            createDate: "2026-01-01T10:00:00Z",
            affectedKeysCount: 1,
          },
        ],
      },
    } as never);
    mockByOp.mockReturnValue({
      isLoading: false,
      data: {
        totalCount: 1,
        timelines: [
          {
            itemId: "t1",
            logFrom: "Rollback",
            userName: "Alice",
            createDate: "2026-01-01T10:00:00Z",
            previousData: { keyName: "k", resources: [{ culture: "en-US", value: "Old" }] },
            currentData: { keyName: "k", resources: [{ culture: "en-US", value: "New" }] },
          },
        ],
      },
    } as never);
    renderWithProviders(<LocalizationTimeline />);
    fireEvent.click(screen.getByText("Rolled back by Alice"));
    // The detail modal renders the diff (Old → New).
    expect(screen.getByText("Old")).toBeTruthy();
    expect(screen.getByText("New")).toBeTruthy();
  });

  it("lets a 61 letter name in the detail title wrap at any letter, in full (os#640)", () => {
    const userName = "Ada Wolfeschlegelsteinhausenbergerdorffvoralternwarengewissenhaft";
    const operation = {
      operationId: "op-long",
      logFrom: "Rollback",
      userName,
      createDate: "2026-01-01T10:00:00Z",
      affectedKeysCount: 1,
    };
    mockTimeline.mockReturnValue({
      isLoading: false,
      data: { totalCount: 1, operations: [operation] },
    } as never);
    mockByOp.mockReturnValue({
      isLoading: false,
      data: {
        totalCount: 1,
        timelines: [
          {
            itemId: "t-long",
            logFrom: "Rollback",
            userName,
            createDate: "2026-01-01T10:00:00Z",
            previousData: { keyName: "k", resources: [] },
            currentData: { keyName: "k", resources: [] },
          },
        ],
      },
    } as never);
    renderWithProviders(<LocalizationTimeline />);
    fireEvent.click(screen.getByText(`Rolled back by ${userName}`));
    const title = screen.getByRole("heading", { name: `Rolled back by ${userName}` });
    expect(title.className).toContain("wrap-anywhere");
    expect(title.className).not.toContain("break-words");
    expect(title.className).not.toContain("wrap-break-word");
  });

  it("should accept a custom card title and description", () => {
    mockTimeline.mockReturnValue({
      isLoading: false,
      data: { totalCount: 0, operations: [] },
    } as never);
    renderWithProviders(
      <LocalizationTimeline
        timelineQuery={{}}
        cardTitle="Activity Log"
        cardDescription="Everything"
      />,
    );
    expect(screen.getByText("Activity Log")).toBeTruthy();
    expect(screen.getByText("Everything")).toBeTruthy();
  });

  it.each([["Enter"], [" "]])(
    "should open the operation detail modal when %s is pressed on a row",
    async (key) => {
      const user = userEvent.setup();
      mockTimeline.mockReturnValue({
        isLoading: false,
        data: {
          totalCount: 1,
          operations: [
            {
              operationId: "op1",
              logFrom: "Rollback",
              userName: "Alice",
              createDate: "2026-01-01T10:00:00Z",
              affectedKeysCount: 1,
            },
          ],
        },
      } as never);
      mockByOp.mockReturnValue({
        isLoading: false,
        data: {
          totalCount: 1,
          timelines: [
            {
              itemId: "t1",
              logFrom: "Rollback",
              userName: "Alice",
              createDate: "2026-01-01T10:00:00Z",
              previousData: { keyName: "k", resources: [{ culture: "en-US", value: "Old" }] },
              currentData: { keyName: "k", resources: [{ culture: "en-US", value: "New" }] },
            },
          ],
        },
      } as never);
      renderWithProviders(<LocalizationTimeline />);

      const row = screen.getByRole("button", { name: /Rolled back by Alice/ });
      row.focus();
      await user.keyboard(key === "Enter" ? "{Enter}" : " ");

      expect(screen.getByText("Old")).toBeTruthy();
      expect(screen.getByText("New")).toBeTruthy();
    },
  );

  describe("import that changed no keys (#304 H7, C13)", () => {
    const noChangeOperation = {
      operationId: "imp",
      logFrom: "UilmImport.NoChange",
      userName: "Ana",
      createDate: "2026-12-07T10:00:00Z",
      affectedKeysCount: 1,
    };

    it("shows the no-change entry without a count badge", () => {
      mockTimeline.mockReturnValue({
        isLoading: false,
        data: { totalCount: 1, operations: [noChangeOperation] },
      } as never);
      renderWithProviders(<LocalizationTimeline />);
      expect(screen.getByText("Imported by Ana, no key changes")).toBeTruthy();
      expect(screen.queryByText("1 key")).toBeNull();
    });

    it("shows the no-change detail in the operation dialog", () => {
      mockTimeline.mockReturnValue({
        isLoading: false,
        data: { totalCount: 1, operations: [noChangeOperation] },
      } as never);
      mockByOp.mockReturnValue({
        isLoading: false,
        data: {
          totalCount: 1,
          timelines: [
            {
              itemId: "t1",
              logFrom: "UilmImport.NoChange",
              userName: "Ana",
              createDate: "2026-12-07T10:00:00Z",
              previousData: null,
              currentData: null,
            },
          ],
        },
      } as never);
      renderWithProviders(<LocalizationTimeline />);
      fireEvent.click(screen.getByText("Imported by Ana, no key changes"));
      expect(screen.getByText("No key changes")).toBeTruthy();
      expect(screen.getByText("This import changed no keys.")).toBeTruthy();
      expect(screen.queryByText("No changes published")).toBeNull();
    });

    it("keeps the import texts and the default for an unknown source", () => {
      mockTimeline.mockReturnValue({
        isLoading: false,
        data: {
          totalCount: 3,
          operations: [
            {
              ...noChangeOperation,
              operationId: "a",
              logFrom: "UilmImport.Update",
              affectedKeysCount: 2,
            },
            { ...noChangeOperation, operationId: "b", logFrom: "UilmImport.Insert" },
            { ...noChangeOperation, operationId: "c", logFrom: "Something.New" },
          ],
        },
      } as never);
      renderWithProviders(<LocalizationTimeline />);
      expect(screen.getByText("Updated by import by Ana")).toBeTruthy();
      expect(screen.getByText("Inserted by import by Ana")).toBeTruthy();
      expect(screen.getByText("A translation action occurred")).toBeTruthy();
      expect(screen.getByText("2 keys")).toBeTruthy();
    });
  });
});
