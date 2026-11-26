import { beforeEach, describe, expect, it, vi } from "vitest";
import { screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { MemoryRouter } from "react-router";
import { renderWithProviders } from "@/modules/logic/test-utils/test-providers/render";

vi.mock("@/modules/logic/services/secret.service", async () => {
  const actual = await import("@/modules/logic/services/secret.service");
  const { mockSecretService } = await import("@/modules/logic/proxy/test-support/mock-secret-service");
  return { ...actual, secretService: mockSecretService };
});

vi.mock("@monaco-editor/react", () => ({
  default: ({ value, onChange }: { value?: string; onChange?: (val: string) => void }) => (
    <textarea
      data-testid="mock-monaco-editor"
      value={value || ""}
      onChange={(e) => onChange?.(e.target.value)}
    />
  ),
}));

import { secretService } from "@/modules/logic/services/secret.service";
import { scheduleService } from "@/modules/logic/scheduler/services/schedule.service";
import { ScheduleForm } from "@/modules/logic/scheduler/components/schedule-form";
import { ISchedule, ScheduleKind, ScheduleTriggerType } from "@/modules/logic/scheduler/types/schedule.service.type";

const TOKEN = "{{$VAR.stripe-api-key}}";

const schedule: ISchedule = {
  itemId: "sched-1",
  organizationId: "org-1",
  name: "Daily Report",
  description: "",
  payload: '{"key":""}',
  cronExpression: "0 9 * * *",
  startDate: null,
  endDate: null,
  isActive: true,
  kind: ScheduleKind.Application,
  triggerType: ScheduleTriggerType.Webhook,
  webhook: {
    url: "https://example.com/api/webhook",
    method: "POST",
    headers: { Authorization: "Bearer plain", "X-Other": "x" },
    signingSecret: "",
  },
};

const renderEdit = () =>
  renderWithProviders(
    <MemoryRouter>
      <ScheduleForm mode="edit" schedule={schedule} />
    </MemoryRouter>,
  );

const picker = (target: string) =>
  screen.getByRole("button", { name: `Insert a configuration variable into ${target}` });

const pick = async (user: ReturnType<typeof userEvent.setup>, trigger: HTMLElement) => {
  await user.click(trigger);
  await user.click(await screen.findByRole("option", { name: "stripe-api-key" }));
};

describe("ScheduleForm secret variables", () => {
  beforeEach(() => {
    vi.restoreAllMocks();
    vi.spyOn(scheduleService, "previewScheduleRuns").mockResolvedValue({
      isSuccess: true,
      data: { occurrencesUtc: [] },
    });
  });

  it("offers a key button on every header value and on the payload, never on header names", () => {
    renderEdit();

    expect(picker("Header 1 value")).toBeTruthy();
    expect(picker("Header 2 value")).toBeTruthy();
    expect(picker("Payload")).toBeTruthy();
    expect(screen.getAllByRole("button", { name: /insert a configuration variable/i })).toHaveLength(3);
  });

  it("keeps the key button hidden until the field is hovered or focused", () => {
    renderEdit();

    const slot = picker("Header 1 value").parentElement as HTMLElement;
    expect(slot.className).toContain("opacity-0");
    expect(slot.className).toContain("group-hover/var:opacity-100");
    expect(slot.className).toContain("group-focus-within/var:opacity-100");
    expect(slot.parentElement?.className).toContain("group/var");
  });

  it("lists the tenant's secret names in the popover", async () => {
    const user = userEvent.setup();
    renderEdit();

    await user.click(picker("Header 1 value"));

    expect(await screen.findByRole("option", { name: "stripe-api-key" })).toBeTruthy();
    expect(screen.getByRole("option", { name: "sendgrid-api-key" })).toBeTruthy();
    expect(screen.getByText("Configuration variables")).toBeTruthy();
  });

  it("replaces the whole header value with the token and focuses it", async () => {
    const user = userEvent.setup();
    renderEdit();

    await pick(user, picker("Header 1 value"));

    const input = screen.getByDisplayValue(TOKEN) as HTMLInputElement;
    expect(screen.queryByDisplayValue("Bearer plain")).toBeNull();
    expect(screen.getByDisplayValue("x")).toBeTruthy();
    await waitFor(() => expect(document.activeElement).toBe(input));
  });

  it("puts the token in the payload, quoted when it is outside a JSON string", async () => {
    const user = userEvent.setup();
    renderEdit();

    await pick(user, picker("Payload"));

    expect((screen.getByTestId("mock-monaco-editor") as HTMLTextAreaElement).value).toBe(`{"key":""}"${TOKEN}"`);
  });

  it("asks for quotes when a token is written bare in the payload", async () => {
    const user = userEvent.setup();
    const update = vi.spyOn(scheduleService, "updateSchedule");
    renderEdit();

    const editor = screen.getByTestId("mock-monaco-editor");
    await user.clear(editor);
    await user.click(editor);
    await user.paste(`{"pp": ${TOKEN}}`);
    await user.click(screen.getByRole("button", { name: /save changes/i }));

    expect(
      await screen.findByText('Put each {{$VAR.name}} inside double quotes, e.g. "key": "{{$VAR.name}}"'),
    ).toBeTruthy();
    expect(update).not.toHaveBeenCalled();
  });

  it("saves a payload whose token is quoted", async () => {
    const user = userEvent.setup();
    const update = vi.spyOn(scheduleService, "updateSchedule").mockResolvedValue({ isSuccess: true, itemId: "sched-1" });
    renderEdit();

    const editor = screen.getByTestId("mock-monaco-editor");
    await user.clear(editor);
    await user.click(editor);
    await user.paste(`{"pp": "${TOKEN}"}`);
    await user.click(screen.getByRole("button", { name: /save changes/i }));

    await waitFor(() => expect(update).toHaveBeenCalled());
    expect(update.mock.calls[0][0].payload).toBe(`{"pp": "${TOKEN}"}`);
  });

  it("saves the token text, never a value", async () => {
    const user = userEvent.setup();
    const update = vi.spyOn(scheduleService, "updateSchedule").mockResolvedValue({ isSuccess: true, itemId: "sched-1" });
    renderEdit();

    await pick(user, picker("Header 1 value"));
    await user.click(screen.getByRole("button", { name: /save changes/i }));

    await waitFor(() => expect(update).toHaveBeenCalled());
    expect(update.mock.calls[0][0].webhook.headers).toEqual({ Authorization: TOKEN, "X-Other": "x" });
  });

  it("fetches the secret list once for all the pickers on the form", async () => {
    const user = userEvent.setup();
    const getAll = vi.spyOn(secretService, "getAll");
    renderEdit();

    await user.click(picker("Header 1 value"));
    await screen.findByRole("option", { name: "stripe-api-key" });
    await user.keyboard("{Escape}");
    await user.click(picker("Payload"));
    await screen.findByRole("option", { name: "stripe-api-key" });

    expect(getAll).toHaveBeenCalledTimes(1);
  });

  it("closes on Escape without changing the value", async () => {
    const user = userEvent.setup();
    renderEdit();

    await user.click(picker("Header 1 value"));
    await screen.findByRole("option", { name: "stripe-api-key" });
    await user.keyboard("{Escape}");

    await waitFor(() => expect(screen.queryByRole("option", { name: "stripe-api-key" })).toBeNull());
    expect(screen.getByDisplayValue("Bearer plain")).toBeTruthy();
  });

  it("says when the secret list cannot be loaded and leaves the form usable", async () => {
    const user = userEvent.setup();
    vi.spyOn(secretService, "getAll").mockRejectedValue(new Error("down"));
    renderEdit();

    await user.click(picker("Header 1 value"));

    expect(await screen.findByText("Unable to load secret keys")).toBeTruthy();
    expect(screen.getByDisplayValue("Bearer plain")).toBeTruthy();
  });

  it("says when the tenant has no secrets", async () => {
    const user = userEvent.setup();
    vi.spyOn(secretService, "getAll").mockResolvedValue([]);
    renderEdit();

    await user.click(picker("Payload"));

    expect(await screen.findByText("No secret keys — add one in Secret management")).toBeTruthy();
  });

  it("renders no picker while the schedule is loading", () => {
    renderWithProviders(
      <MemoryRouter>
        <ScheduleForm mode="edit" isLoadingSchedule />
      </MemoryRouter>,
    );

    expect(screen.queryAllByRole("button", { name: /insert a configuration variable/i })).toHaveLength(0);
  });
});
