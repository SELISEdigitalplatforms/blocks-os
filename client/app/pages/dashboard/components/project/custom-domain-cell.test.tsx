import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { describe, expect, it, vi } from "vitest";

// The tooltip text is rendered inline so it can be asserted without hovering.
vi.mock("@/components/ui-kits/tooltip/tooltip", () => {
  const Passthrough = ({ children }: { children?: React.ReactNode }) => <>{children}</>;
  return {
    Tooltip: Passthrough,
    TooltipTrigger: Passthrough,
    TooltipContent: ({ children }: { children?: React.ReactNode }) => (
      <span data-testid="more-tooltip">{children}</span>
    ),
  };
});

import { CustomDomainCell } from "./custom-domain-cell";

const links = () =>
  screen.getAllByRole("link").map((link) => ({
    text: link.textContent,
    href: link.getAttribute("href"),
  }));

describe("CustomDomainCell", () => {
  it("T1: offers Set when the repository has no custom domain", async () => {
    const onSet = vi.fn();
    render(<CustomDomainCell domains={[]} onSet={onSet} />);

    await userEvent.setup().click(screen.getByRole("button", { name: "Set" }));

    expect(onSet).toHaveBeenCalledTimes(1);
    expect(screen.queryByRole("link")).toBeNull();
  });

  it("T2/H1: a single domain is a link to its host, without a Primary pill", () => {
    render(<CustomDomainCell domains={["https://asif.example.online/"]} onSet={vi.fn()} />);

    expect(links()).toEqual([{ text: "asif.example.online", href: "https://asif.example.online" }]);
    const link = screen.getByRole("link");
    expect(link.getAttribute("target")).toBe("_blank");
    expect(link.getAttribute("rel")).toBe("noopener noreferrer");
    expect(screen.queryByText("Primary")).toBeNull();
  });

  it("T2/H1: two domains in stored order, the first marked Primary", () => {
    render(
      <CustomDomainCell
        domains={["https://asif.example.online", "https://test.example.online"]}
        onSet={vi.fn()}
      />,
    );

    expect(links().map((link) => link.text)).toEqual([
      "asif.example.online",
      "test.example.online",
    ]);
    const primary = screen.getByText("Primary");
    expect(primary.closest("li")?.textContent).toContain("asif.example.online");
    expect(screen.queryByRole("button")).toBeNull();
  });

  it("T3/H2: past two domains, shows two and a +N more button listing the hidden hosts", () => {
    render(
      <CustomDomainCell
        domains={["a", "b", "c", "d", "e"].map((name) => `https://${name}.example.com`)}
        onSet={vi.fn()}
      />,
    );

    expect(links().map((link) => link.text)).toEqual(["a.example.com", "b.example.com"]);
    const more = screen.getByRole("button", { name: "+3 more" });
    expect(more.getAttribute("aria-expanded")).toBe("false");
    expect(screen.getByTestId("more-tooltip").textContent).toBe(
      "c.example.com, d.example.com, e.example.com",
    );
  });

  it("T4/H3: expanding shows every domain and Show less, which collapses again", async () => {
    const user = userEvent.setup();
    render(
      <CustomDomainCell
        domains={["a", "b", "c"].map((name) => `https://${name}.example.com`)}
        onSet={vi.fn()}
      />,
    );

    await user.click(screen.getByRole("button", { name: "+1 more" }));

    expect(links()).toHaveLength(3);
    const less = screen.getByRole("button", { name: "Show less" });
    expect(less.getAttribute("aria-expanded")).toBe("true");
    expect(screen.queryByTestId("more-tooltip")).toBeNull();

    await user.click(less);

    expect(links()).toHaveLength(2);
    expect(screen.getByRole("button", { name: "+1 more" })).toBeTruthy();
  });
});
