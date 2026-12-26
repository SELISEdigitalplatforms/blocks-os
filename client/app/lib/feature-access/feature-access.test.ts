import { describe, expect, it } from "vitest";
import { accessFromGrants, OPEN_ACCESS } from "./feature-access";

describe("accessFromGrants (SPEC37 §6.2)", () => {
  it("an owner holds everything, whatever the row says", () => {
    const access = accessFromGrants([], true);
    expect(access.can("roles", "manage")).toBe(true);
    expect(access.holdsAny("users")).toBe(true);
    expect(access.hasAnyMenu).toBe(true);
  });

  it("* holds every operation, also of menus added later", () => {
    const access = accessFromGrants(["*"], false);
    expect(access.can("new-menu", "anything")).toBe(true);
    expect(access.holdsAny("new-menu")).toBe(true);
  });

  it("single grants answer only for their own feature and operation", () => {
    const access = accessFromGrants(["secrets::view", "secrets::rotate"], false);
    expect(access.can("secrets")).toBe(true);
    expect(access.can("secrets", "rotate")).toBe(true);
    expect(access.can("secrets", "reveal")).toBe(false);
    expect(access.holdsAny("secrets")).toBe(true);
    expect(access.holdsAny("secrets-extra")).toBe(false);
    expect(access.holdsAny("roles")).toBe(false);
    expect(access.hasAnyMenu).toBe(true);
  });

  it("a menu without view shows with any operation (Overview's domains)", () => {
    const access = accessFromGrants(["overview::domains"], false);
    expect(access.can("overview")).toBe(false);
    expect(access.holdsAny("overview")).toBe(true);
  });

  it("a missing environment holds nothing", () => {
    const access = accessFromGrants(undefined, false);
    expect(access.can("secrets")).toBe(false);
    expect(access.holdsAny("secrets")).toBe(false);
    expect(access.hasAnyMenu).toBe(false);
  });

  it("outside an environment everything is open, as before", () => {
    expect(OPEN_ACCESS.can("roles", "manage")).toBe(true);
    expect(OPEN_ACCESS.holdsAny("roles")).toBe(true);
    expect(OPEN_ACCESS.retry()).toBeUndefined();
  });
});
