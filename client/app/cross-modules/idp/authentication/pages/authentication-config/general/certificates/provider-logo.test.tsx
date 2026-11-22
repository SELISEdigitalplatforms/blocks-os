import { fireEvent, render } from "@testing-library/react";
import { describe, expect, it } from "vitest";
import {
  findExternalIdp,
  type ExternalIdp,
} from "@blocks-idp/authentication/constants/authentication.constant";
import { ProviderLogo } from "./provider-logo";

const type = (name: string) => findExternalIdp(name) as ExternalIdp;

describe("ProviderLogo", () => {
  it.each(["Okta", "Auth0"])("puts the 20 px %s mark in a white rounded box (H17)", (name) => {
    const { container } = render(<ProviderLogo provider={type(name)} size="inline" />);

    const img = container.querySelector("img") as HTMLImageElement;
    expect(img.getAttribute("src")).toBe(type(name).imageSrc);
    expect(img.getAttribute("alt")).toBe("");
    expect(img.className).toContain("h-5 w-5");
    const box = img.parentElement as HTMLElement;
    expect(box.className).toContain("bg-white");
    expect(box.className).toContain("rounded");
    expect(box.getAttribute("aria-hidden")).toBe("true");
  });

  it.each(["Keycloak", "Azure"])("shows the 20 px %s logo bare, without a box (H17)", (name) => {
    const { container } = render(<ProviderLogo provider={type(name)} size="inline" />);

    const img = container.firstElementChild as HTMLImageElement;
    expect(img.tagName).toBe("IMG");
    expect(img.getAttribute("alt")).toBe("");
    expect(img.className).toBe("h-5 w-5 shrink-0 object-contain");
    expect(container.querySelector(".bg-white")).toBeNull();
  });

  it.each([
    ["Okta", "bg-white"],
    ["Auth0", "bg-white"],
    ["Keycloak", "bg-background"],
    ["Azure", "bg-background"],
  ])("draws the 40 px %s tile on %s", (name, background) => {
    const { container } = render(<ProviderLogo provider={type(name)} size="tile" />);

    const tile = container.firstElementChild as HTMLElement;
    expect(tile.className).toContain("h-10 w-10");
    expect(tile.className).toContain("rounded-[10px]");
    expect(tile.className).toContain("border");
    expect(tile.className).toContain(background);
    expect(tile.className).not.toContain(background === "bg-white" ? "bg-background" : "bg-white");
    const img = tile.querySelector("img") as HTMLImageElement;
    expect(img.getAttribute("alt")).toBe("");
    expect(img.className).toContain("h-5 w-5");
  });

  it("shows the shared fallback icon for Others and unknown names, with no image", () => {
    for (const provider of [type("Others"), undefined]) {
      const { container, unmount } = render(<ProviderLogo provider={provider} size="tile" />);
      const tile = container.firstElementChild as HTMLElement;
      expect(container.querySelector("img")).toBeNull();
      expect(tile.className).toContain("bg-muted");
      expect(tile.className).not.toContain("border");
      expect(tile.getAttribute("aria-hidden")).toBe("true");
      expect(tile.querySelector("svg")?.getAttribute("class")).toContain("text-muted-foreground");
      unmount();
    }

    const { container } = render(<ProviderLogo provider={undefined} size="inline" />);
    const box = container.firstElementChild as HTMLElement;
    expect(box.className).toContain("h-5 w-5");
    expect(box.className).toContain("bg-muted");
    expect(box.getAttribute("aria-hidden")).toBe("true");
    expect(box.querySelector("svg")?.getAttribute("class")).toContain("h-3.5 w-3.5");
  });

  it.each(["tile", "inline"] as const)(
    "swaps a %s logo that fails to load for the fallback, without the white backing (C2)",
    (size) => {
      const { container } = render(<ProviderLogo provider={type("Okta")} size={size} />);

      fireEvent.error(container.querySelector("img") as HTMLImageElement);

      expect(container.querySelector("img")).toBeNull();
      expect(container.querySelector(".bg-white")).toBeNull();
      const fallback = container.firstElementChild as HTMLElement;
      expect(fallback.className).toContain("bg-muted");
      expect(fallback.getAttribute("aria-hidden")).toBe("true");
    },
  );

  it("tries a new logo afresh after an earlier one failed", () => {
    const { container, rerender } = render(<ProviderLogo provider={type("Okta")} size="inline" />);
    fireEvent.error(container.querySelector("img") as HTMLImageElement);
    expect(container.querySelector("img")).toBeNull();

    rerender(<ProviderLogo provider={type("Keycloak")} size="inline" />);

    expect(container.querySelector("img")?.getAttribute("src")).toBe(type("Keycloak").imageSrc);
  });
});
