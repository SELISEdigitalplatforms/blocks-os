import { describe, expect, it, vi } from "vitest";
import { fireEvent, screen } from "@testing-library/react";
import { renderWithProviders } from "@/modules/logic/test-utils/test-providers/render";
import { LimitsSection, parseLimit } from "@/modules/logic/function-app/components/settings-editor/sections/limits-section";
import { serveRules } from "@/modules/logic/function-app/test-utils/fn-rules";

const BODY = "Largest request body";
const RATE = "Calls a minute";

describe("parseLimit", () => {
  it("EmptyIsTheDefault_WholeNumbersInRangeAreKept_OthersAreInvalid", () => {
    expect(parseLimit("  ", 10)).toBeUndefined();
    expect(parseLimit("5", 10)).toBe(5);
    expect(parseLimit("0", 10)).toBeNull();
    expect(parseLimit("11", 10)).toBeNull();
    expect(parseLimit("1.5", 10)).toBeNull();
    expect(parseLimit("-2", 10)).toBeNull();
    expect(parseLimit("abc", 10)).toBeNull();
  });
});

describe("LimitsSection", () => {
  it("ShowsTheSavedLimits_AndSavesAValidChangeAtOnce", () => {
    const onChange = vi.fn();
    renderWithProviders(<LimitsSection settings={{ bodyLimitBytes: 2048 }} onChange={onChange} />);

    expect(screen.getByLabelText(BODY)).toHaveValue("2048");
    expect(screen.getByLabelText(RATE)).toHaveValue("");
    fireEvent.change(screen.getByLabelText(RATE), { target: { value: "60" } });

    expect(onChange).toHaveBeenCalledWith({ rateLimitPerMinute: 60 });
  });

  it("EmptyingABox_RemovesTheLimit", () => {
    const onChange = vi.fn();
    renderWithProviders(<LimitsSection settings={{ bodyLimitBytes: 2048 }} onChange={onChange} />);

    fireEvent.change(screen.getByLabelText(BODY), { target: { value: "" } });

    expect(onChange).toHaveBeenCalledWith({ bodyLimitBytes: undefined });
  });

  it("AboveTheServicesCap_ShowsAnErrorAndSavesNothing", () => {
    const restore = serveRules((rules) => ({ ...rules, functionLimits: { ...rules.functionLimits, maxBodyLimitBytes: 4096 } }));
    const onChange = vi.fn();
    renderWithProviders(<LimitsSection settings={{}} onChange={onChange} />);

    fireEvent.change(screen.getByLabelText(BODY), { target: { value: "4097" } });

    expect(screen.getByRole("alert")).toHaveTextContent("Use a whole number from 1 to 4,096.");
    expect(onChange).not.toHaveBeenCalled();
    restore();
  });
});
