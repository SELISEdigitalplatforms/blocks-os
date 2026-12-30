import { describe, expect, it, vi } from "vitest";
import { fireEvent, screen } from "@testing-library/react";
import { renderWithProviders } from "@/modules/logic/test-utils/test-providers/render";
import { AuthTab } from "@/modules/logic/function-app/pages/playground-page/request/auth-tab";
import { newDraft, type IRequestDraft } from "@/modules/logic/function-app/utils/playground/model";

const b64 = (value: object) => btoa(JSON.stringify(value)).replaceAll("+", "-").replaceAll("/", "_").replaceAll("=", "");
const jwt = (claims: object) => `${b64({ alg: "RS256" })}.${b64(claims)}.sig`;
const FUTURE = Math.floor(Date.now() / 1000) + 3600;

const show = (patch: Partial<IRequestDraft>, values = new Map<string, string>(), onChange = vi.fn()) => {
  renderWithProviders(<AuthTab draft={newDraft({ authMode: "bearer", ...patch })} onChange={onChange} tenantKey="T1" values={values} />);
  return onChange;
};

describe("Auth tab token", () => {
  it("is masked until the eye button is pressed", () => {
    show({ token: "abc.def.ghi" });
    const field = screen.getByLabelText("Token");
    expect(field).toHaveAttribute("type", "password");
    fireEvent.click(screen.getByRole("button", { name: "Show token" }));
    expect(field).toHaveAttribute("type", "text");
    expect(screen.getByRole("button", { name: "Hide token" })).toBeVisible();
  });

  it("a pasted 'Bearer ' prefix and spaces are removed before the draft keeps it", () => {
    const onChange = show({});
    fireEvent.change(screen.getByLabelText("Token"), { target: { value: "  Bearer abc.def.ghi " } });
    expect(onChange).toHaveBeenCalledWith({ token: "abc.def.ghi" });
  });

  it("Clear empties the token", () => {
    const onChange = show({ token: "abc" });
    fireEvent.click(screen.getByRole("button", { name: /Clear/ }));
    expect(onChange).toHaveBeenCalledWith({ token: "" });
  });

  it("shows a summary of a JWT without the token itself", () => {
    const token = jwt({ sub: "u1", email: "ann@example.com", tenant_id: "T1", exp: FUTURE, iat: FUTURE - 60 });
    show({ token });
    expect(screen.getByText("ann@example.com")).toBeVisible();
    expect(screen.getByText(/in 59 min|in 1 h/)).toBeVisible();
    expect(screen.queryByText(token)).not.toBeInTheDocument();
    expect(screen.queryByText("Token is for another project")).not.toBeInTheDocument();
  });

  it("warns for an expired token and for another project", () => {
    show({ token: jwt({ sub: "u1", tenant_id: "OTHER", exp: Math.floor(Date.now() / 1000) - 600 }) });
    expect(screen.getByText("Expired")).toBeVisible();
    expect(screen.getByText("Token is for another project")).toBeVisible();
  });

  it("warns when it is not a JWT, and for a {{variable}}: uses it, or says it is unknown", () => {
    const first = renderWithProviders(<AuthTab draft={newDraft({ authMode: "bearer", token: "plain" })} onChange={vi.fn()} tenantKey="T1" values={new Map()} />);
    expect(screen.getByText(/doesn't look like a JWT/)).toBeVisible();
    first.unmount();
    const second = renderWithProviders(<AuthTab draft={newDraft({ authMode: "bearer", token: "{{tok}}" })} onChange={vi.fn()} tenantKey="T1" values={new Map([["tok", "plain"]])} />);
    expect(screen.getByText("Uses variable tok")).toBeVisible();
    second.unmount();
    renderWithProviders(<AuthTab draft={newDraft({ authMode: "bearer", token: "{{nope}}" })} onChange={vi.fn()} tenantKey="T1" values={new Map()} />);
    expect(screen.getByText(/Variable nope is not defined/)).toBeVisible();
  });
});
