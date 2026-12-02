import { describe, expect, it } from "vitest";
import type { IEmailConfig } from "@blocks-communication/mail/models/email";
import {
  ORGANIZATION_DEFAULT_CONFIGURATION,
  fromConfigurationValue,
  languageNameOf,
  outboundConfigurationGroups,
  resolveOrganizationDefault,
  sharedOrganizationDefault,
  toConfigurationValue,
} from "./template-organization";

const config = (c: Partial<IEmailConfig> & { itemId: string }) =>
  ({ name: c.itemId, isInbound: false, isDefault: false, ...c }) as IEmailConfig;

const configs = [
  config({ itemId: "def", isDefault: true }),
  config({ itemId: "gmail", organizationId: "default" }),
  config({ itemId: "inbox", isInbound: true }),
  config({ itemId: "acme-smtp", organizationId: "acme" }),
  config({ itemId: "acme-ses", organizationId: "acme", isOrganizationDefault: true }),
  config({ itemId: "acme-in", organizationId: "acme", isInbound: true }),
  config({ itemId: "globex", organizationId: "globex", isOrganizationDefault: true }),
];

describe("template configuration helpers", () => {
  it("maps Organization default to an empty configuration id and back (D9)", () => {
    expect(toConfigurationValue("")).toBe(ORGANIZATION_DEFAULT_CONFIGURATION);
    expect(toConfigurationValue(undefined)).toBe(ORGANIZATION_DEFAULT_CONFIGURATION);
    expect(toConfigurationValue("acme-smtp")).toBe("acme-smtp");
    expect(fromConfigurationValue(ORGANIZATION_DEFAULT_CONFIGURATION)).toBe("");
    expect(fromConfigurationValue("acme-smtp")).toBe("acme-smtp");
  });

  it("groups outbound configurations: the organization's, then the Default organization's (H8, H9)", () => {
    const acme = outboundConfigurationGroups(configs, "acme");
    expect(acme.own.map((c) => c.itemId)).toEqual(["acme-smtp", "acme-ses"]);
    expect(acme.shared.map((c) => c.itemId)).toEqual(["def", "gmail"]);

    const fallback = outboundConfigurationGroups(configs, "default");
    expect(fallback.own).toEqual([]);
    expect(fallback.shared.map((c) => c.itemId)).toEqual(["def", "gmail"]);
  });

  it("resolves Organization default to the organization's default, then the project default (H7)", () => {
    expect(resolveOrganizationDefault(configs, "acme")?.itemId).toBe("acme-ses");
    expect(resolveOrganizationDefault(configs, "initech")?.itemId).toBe("def");
    expect(resolveOrganizationDefault(configs, "default")?.itemId).toBe("def");
    expect(
      resolveOrganizationDefault(
        [
          config({
            itemId: "x",
            organizationId: "acme",
            isOrganizationDefault: true,
            isInbound: true,
          }),
        ],
        "acme",
      ),
    ).toBeUndefined();
  });

  it("resolves Organization default to the organization's default, then the project default, then the platform default (H10)", () => {
    const platform = config({ itemId: "platform", organizationId: "default", isDefault: true });
    const project = config({
      itemId: "project",
      organizationId: "default",
      isProjectFallback: true,
    });
    const acmeDefault = config({
      itemId: "acme-own",
      organizationId: "acme",
      isOrganizationDefault: true,
    });
    const inboundProject = config({ itemId: "in", isInbound: true, isProjectFallback: true });

    expect(resolveOrganizationDefault([platform, project, acmeDefault], "acme")?.itemId).toBe(
      "acme-own",
    );
    expect(resolveOrganizationDefault([platform, project, acmeDefault], "initech")?.itemId).toBe(
      "project",
    );
    expect(resolveOrganizationDefault([platform, project], "default")?.itemId).toBe("project");
    expect(resolveOrganizationDefault([platform, inboundProject], "acme")?.itemId).toBe("platform");
  });

  describe("shared organization default (Phase 2, H12)", () => {
    const platform = config({ itemId: "platform", organizationId: "default", isDefault: true });
    const project = config({
      itemId: "project",
      organizationId: "default",
      isProjectFallback: true,
    });
    const g2 = config({ itemId: "g2", defaultForOrganizationIds: ["acme", "globex"] });
    const g3 = config({
      itemId: "g3",
      organizationId: "default",
      defaultForOrganizationIds: ["initech"],
    });
    const acmeOwn = config({
      itemId: "acme-own",
      organizationId: "acme",
      isOrganizationDefault: true,
    });
    const all = [platform, project, g2, g3, acmeOwn];

    it("puts the organization's own default first, then the shared one, then the project and platform defaults", () => {
      expect(resolveOrganizationDefault(all, "acme")?.itemId).toBe("acme-own");
      expect(resolveOrganizationDefault(all, "globex")?.itemId).toBe("g2");
      expect(resolveOrganizationDefault(all, "initech")?.itemId).toBe("g3");
      expect(resolveOrganizationDefault(all, "umbrella")?.itemId).toBe("project");
      expect(resolveOrganizationDefault([platform, g2], "umbrella")?.itemId).toBe("platform");
    });

    it("never resolves the Default organization through a list (C18)", () => {
      const listsDefault = config({ itemId: "odd", defaultForOrganizationIds: ["default"] });
      expect(sharedOrganizationDefault([listsDefault], "default")).toBeUndefined();
      expect(resolveOrganizationDefault([platform, project, listsDefault], "default")?.itemId).toBe(
        "project",
      );
    });

    it("picks the lowest id, in ordinal order, when two configurations list the organization (C11)", () => {
      const upper = config({ itemId: "B-1", defaultForOrganizationIds: ["acme"] });
      const lower = config({ itemId: "a-1", defaultForOrganizationIds: ["acme"] });
      const lowest = config({ itemId: "A-1", defaultForOrganizationIds: ["acme"] });
      expect(sharedOrganizationDefault([lower, upper], "acme")?.itemId).toBe("B-1");
      expect(sharedOrganizationDefault([lower, lowest, upper], "acme")?.itemId).toBe("A-1");
    });

    it("ignores inbound and other organizations' configurations that list it", () => {
      const inbound = config({
        itemId: "in",
        isInbound: true,
        defaultForOrganizationIds: ["acme"],
      });
      const other = config({
        itemId: "globex-1",
        organizationId: "globex",
        defaultForOrganizationIds: ["acme"],
      });
      expect(sharedOrganizationDefault([inbound, other], "acme")).toBeUndefined();
    });
  });

  it("names a language from the project's languages, else shows its code (D10)", () => {
    const languages = [{ languageCode: "en-US", languageName: "English" }];
    expect(languageNameOf("en-US", languages)).toBe("English");
    expect(languageNameOf("xx-YY", languages)).toBe("xx-YY");
    expect(languageNameOf("", languages)).toBe("-");
  });
});
