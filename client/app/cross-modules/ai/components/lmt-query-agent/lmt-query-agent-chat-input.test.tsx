import { createRef } from "react";
import { render, screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { useForm } from "react-hook-form";
import { describe, expect, it, vi } from "vitest";
import { LMTQueryAgentChatInput } from "./lmt-query-agent-chat-input";
import type { LmtQueryAgentForm } from "./utils";

const Harness = ({
  isThinking = false,
  onSubmit = vi.fn(),
  onKeyDown,
  onStop,
  inputRef,
}: {
  isThinking?: boolean;
  onSubmit?: (d: LmtQueryAgentForm) => void;
  onKeyDown?: (e: React.KeyboardEvent<HTMLTextAreaElement>) => void;
  onStop?: () => void;
  inputRef?: React.Ref<HTMLTextAreaElement>;
}) => {
  const form = useForm<LmtQueryAgentForm>({ defaultValues: { query: "" } });
  return (
    <LMTQueryAgentChatInput
      ref={inputRef}
      form={form}
      isThinking={isThinking}
      onSubmit={onSubmit}
      onKeyDown={onKeyDown}
      onStop={onStop}
    />
  );
};

describe("LMTQueryAgentChatInput", () => {
  it("disables the send button when the query is empty", () => {
    render(<Harness />);
    expect(
      (screen.getByRole("button", { name: "Send message" }) as HTMLButtonElement).disabled,
    ).toBe(true);
  });

  it("enables and submits once a query is typed", async () => {
    const onSubmit = vi.fn();
    const user = userEvent.setup();
    render(<Harness onSubmit={onSubmit} />);
    await user.type(screen.getByLabelText("Message input"), "show errors");
    const send = screen.getByRole("button", { name: "Send message" }) as HTMLButtonElement;
    expect(send.disabled).toBe(false);
    await user.click(send);
    await waitFor(() => expect(onSubmit).toHaveBeenCalled());
  });

  it("disables the input while the agent is thinking", () => {
    render(<Harness isThinking />);
    expect((screen.getByLabelText("Message input") as HTMLTextAreaElement).disabled).toBe(true);
    expect(
      (screen.getByRole("button", { name: "Send message" }) as HTMLButtonElement).disabled,
    ).toBe(true);
  });

  it("forwards key events to the provided handler", async () => {
    const onKeyDown = vi.fn();
    const user = userEvent.setup();
    render(<Harness onKeyDown={onKeyDown} />);
    await user.type(screen.getByLabelText("Message input"), "a");
    expect(onKeyDown).toHaveBeenCalled();
  });

  it("shows Stop instead of Send while thinking, as a reachable non-submit button (H10)", async () => {
    const onStop = vi.fn();
    const onSubmit = vi.fn();
    const user = userEvent.setup();
    render(<Harness isThinking onStop={onStop} onSubmit={onSubmit} />);

    expect(screen.queryByRole("button", { name: "Send message" })).toBeNull();
    const stop = screen.getByRole("button", { name: "Stop" }) as HTMLButtonElement;
    expect(stop.type).toBe("button");
    expect(stop.disabled).toBe(false);

    await user.tab();
    expect(document.activeElement).toBe(stop);
    await user.keyboard("{Enter}");
    expect(onStop).toHaveBeenCalledTimes(1);
    expect(onSubmit).not.toHaveBeenCalled();
  });

  it("shows Send, not Stop, when no turn is active (H8)", () => {
    render(<Harness onStop={vi.fn()} />);
    expect(screen.getByRole("button", { name: "Send message" })).toBeTruthy();
    expect(screen.queryByRole("button", { name: "Stop" })).toBeNull();
  });

  it("hands the textarea to the forwarded ref, an object or a callback (K3)", () => {
    const objectRef = createRef<HTMLTextAreaElement>();
    const { unmount } = render(<Harness inputRef={objectRef} />);
    expect(objectRef.current).toBe(screen.getByLabelText("Message input"));
    unmount();

    const callbackRef = vi.fn();
    render(<Harness inputRef={callbackRef} />);
    expect(callbackRef).toHaveBeenCalledWith(screen.getByLabelText("Message input"));
  });
});
