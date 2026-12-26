import { describe, expect, it } from "vitest";
import type { IProjectFeature } from "@blocks-identifier/models/project-access.model";
import {
  EMPTY_ENV,
  countEnvChanges,
  envChanges,
  fromStored,
  groupFeatures,
  levelOf,
  markOfGroup,
  markOfMenu,
  sameEnv,
  setEnvironmentLevel,
  setLevel,
  setMenuAll,
  summaryOf,
  toStored,
  toggleGrant,
} from "./grant-model";

const secrets: IProjectFeature = {
  id: "secrets",
  group: "Secrets & Configs",
  rootOnly: false,
  operations: [{ id: "view" }, { id: "reveal", warn: "plain text" }, { id: "rotate" }],
};
const services: IProjectFeature = {
  id: "services",
  group: "Secrets & Configs",
  rootOnly: false,
  operations: [{ id: "view" }, { id: "register" }],
};
const overview: IProjectFeature = {
  id: "overview",
  group: "General",
  rootOnly: false,
  operations: [{ id: "domains" }],
};
const features = [overview, secrets, services];

describe("grant model", () => {
  it("expands * to full and drops grants the list does not offer (C8)", () => {
    expect(fromStored(["*"], features).full).toBe(true);
    const draft = fromStored(["secrets::view", "gone::op"], features);
    expect([...draft.grants]).toEqual(["secrets::view"]);
    expect(toStored(draft, features)).toEqual(["secrets::view"]);
    expect(fromStored(null, features)).toEqual({ full: false, grants: new Set() });
  });

  it("ticking an action ticks view too (example 1, C4)", () => {
    const next = toggleGrant(EMPTY_ENV, features, secrets, "rotate", true);
    expect(toStored(next, features)).toEqual(["secrets::view", "secrets::rotate"]);
    expect(markOfMenu(next, secrets)).toEqual({ kind: "some", held: 2, total: 3 });
  });

  it("keeps view while another action is held (C4)", () => {
    const held = toggleGrant(EMPTY_ENV, features, secrets, "rotate", true);
    const next = toggleGrant(held, features, secrets, "view", false);
    expect(next.grants.has("secrets::view")).toBe(true);
    const cleared = toggleGrant(
      toggleGrant(held, features, secrets, "rotate", false),
      features,
      secrets,
      "view",
      false,
    );
    expect(cleared.grants.size).toBe(0);
  });

  it("removing one action from * stores every other action (C5, example 3)", () => {
    const full = setEnvironmentLevel(features, "full");
    expect(toStored(full, features)).toEqual(["*"]);
    const next = toggleGrant(full, features, secrets, "reveal", false);
    expect(next.full).toBe(false);
    expect(toStored(next, features)).toEqual([
      "overview::domains",
      "secrets::view",
      "secrets::rotate",
      "services::view",
      "services::register",
    ]);
    expect(levelOf(next, features)).toBe("custom");
  });

  it("sets groups and environments to None, View only and Full (H3)", () => {
    const group = [secrets, services];
    const view = setLevel(EMPTY_ENV, features, group, "view");
    expect(toStored(view, features)).toEqual(["secrets::view", "services::view"]);
    expect(levelOf(view, group)).toBe("view");
    expect(levelOf(setLevel(view, features, group, "full"), group)).toBe("full");
    expect(levelOf(setLevel(view, features, group, "none"), group)).toBe("none");
    const envView = setEnvironmentLevel(features, "view");
    expect(levelOf(envView, features)).toBe("view");
    expect(envView.grants.has("overview::domains")).toBe(false);
    expect(levelOf(setEnvironmentLevel(features, "none"), features)).toBe("none");
    expect(levelOf(EMPTY_ENV, [])).toBe("none");
  });

  it("All actions of one menu", () => {
    const all = setMenuAll(EMPTY_ENV, features, secrets, true);
    expect(markOfMenu(all, secrets)).toEqual({ kind: "full" });
    expect(markOfMenu(setMenuAll(all, features, secrets, false), secrets)).toEqual({
      kind: "none",
    });
    expect(markOfMenu(setLevel(EMPTY_ENV, features, [secrets], "view"), secrets)).toEqual({
      kind: "view",
    });
  });

  it("marks of a closed group count menus", () => {
    const draft = toggleGrant(EMPTY_ENV, features, secrets, "rotate", true);
    expect(markOfGroup(draft, [secrets, services])).toEqual({ kind: "some", held: 1, total: 2 });
    expect(markOfGroup(EMPTY_ENV, [secrets, services])).toEqual({ kind: "none" });
    expect(markOfGroup(setEnvironmentLevel(features, "full"), [secrets])).toEqual({ kind: "full" });
    expect(
      markOfGroup(setLevel(EMPTY_ENV, features, [secrets, services], "view"), [secrets, services]),
    ).toEqual({
      kind: "view",
    });
  });

  it("lists adds and removes by menu, and Full as one change (H4)", () => {
    const saved = fromStored(["secrets::view", "secrets::rotate"], features);
    const draft = toggleGrant(
      toggleGrant(saved, features, secrets, "reveal", true),
      features,
      secrets,
      "rotate",
      false,
    );
    const changes = envChanges(saved, draft, features);
    expect(changes.menus).toHaveLength(1);
    expect(changes.menus[0].adds.map((op) => op.id)).toEqual(["reveal"]);
    expect(changes.menus[0].removes.map((op) => op.id)).toEqual(["rotate"]);
    expect(countEnvChanges(changes, true)).toBe(1);
    const full = envChanges(saved, setEnvironmentLevel(features, "full"), features);
    expect(full.becomesFull).toBe(true);
    expect(countEnvChanges(full, true)).toBe(1);
    expect(countEnvChanges({ becomesFull: false, menus: [] }, true)).toBe(1);
    expect(countEnvChanges({ becomesFull: false, menus: [] }, false)).toBe(0);
    expect(sameEnv(saved, saved, features)).toBe(true);
    expect(sameEnv(saved, draft, features)).toBe(false);
  });

  it("summarises an environment for the People list (H11)", () => {
    expect(summaryOf(["*"], features)).toEqual({ kind: "full" });
    expect(summaryOf([], features)).toEqual({ kind: "unset" });
    expect(summaryOf(null, features)).toEqual({ kind: "unset" });
    expect(summaryOf(["secrets::view", "services::view"], features)).toEqual({ kind: "view" });
    expect(summaryOf(["secrets::view", "secrets::rotate"], features)).toEqual({
      kind: "menus",
      count: 1,
    });
    const everything = ["overview::domains", "secrets::view", "secrets::reveal", "secrets::rotate"];
    expect(summaryOf([...everything, "services::view", "services::register"], features)).toEqual({
      kind: "full",
    });
  });

  it("groups features in list order", () => {
    expect(groupFeatures(features).map((group) => [group.id, group.features.length])).toEqual([
      ["General", 1],
      ["Secrets & Configs", 2],
    ]);
    expect(groupFeatures([{ id: "x", rootOnly: false, operations: [] }])[0].id).toBe("");
  });
});
