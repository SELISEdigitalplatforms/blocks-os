import { describe, expect, it, vi } from "vitest";
import {
  canOpenPage,
  canOpenUserDetails,
  openableRowProps,
  operationsForPage,
} from "./page-operations";

const holding =
  (grants: string[]) =>
  (feature: string, operation = "view") =>
    grants.includes(`${feature}::${operation}`);

describe("page-operations (SPEC38 §6.5)", () => {
  it("knows the page of one mail and of one user, by whole segments", () => {
    expect(operationsForPage("email-management/usage/abc")?.operations).toEqual(["mailbox"]);
    expect(operationsForPage("iam/user-detail/abc")?.feature).toBe("users");
    expect(operationsForPage("email-management")).toBeNull();
    expect(operationsForPage("email-management/usages")).toBeNull();
    expect(operationsForPage("iam/users")).toBeNull();
  });

  it("any one operation of the page opens it", () => {
    const rule = operationsForPage("iam/user-detail/x");
    expect(rule && canOpenPage(rule, holding(["users::view"]))).toBe(false);
    expect(rule && canOpenPage(rule, holding(["users::roles"]))).toBe(true);
  });

  it("user details: users::details or an action on that page, not view, create, import or organizations", () => {
    expect(canOpenUserDetails(holding(["users::view", "users::create", "users::import"]))).toBe(
      false,
    );
    expect(canOpenUserDetails(holding(["organizations::view"]))).toBe(false);
    for (const operation of ["details", "edit", "roles", "status", "reset", "revoke"]) {
      expect(canOpenUserDetails(holding([`users::${operation}`]))).toBe(true);
    }
  });

  it("a row that opens a page is a button with Enter and Space; otherwise it has no props", () => {
    const open = vi.fn();
    const props = openableRowProps(true, open);
    expect(props).toMatchObject({ role: "button", tabIndex: 0 });
    props.onKeyDown?.({ key: "Enter" });
    props.onKeyDown?.({ key: " " });
    props.onKeyDown?.({ key: "a" });
    props.onClick?.();
    expect(open).toHaveBeenCalledTimes(3);
    expect(openableRowProps(false, open)).toEqual({});
  });
});
