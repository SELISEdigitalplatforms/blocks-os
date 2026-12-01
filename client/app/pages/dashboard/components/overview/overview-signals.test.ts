import { describe, expect, it } from "vitest";
import type { IEnvRepository } from "@seliseblocks/genesis-os/models";
import type { IDomain } from "@/models/project.model";
import { deploymentDate, getAttentionItems, getGlanceStats, greetingKey } from "./overview-signals";

const domain = (name: string, verified: boolean, domainType: IDomain["domainType"] = "Custom") =>
  ({ domain: name, cookieDomain: `.${name}`, isDomainVerified: verified, domainType }) as IDomain;
const repo = (repoName: string, lastDeploymentDate: string) =>
  ({ repoName, lastDeploymentDate }) as unknown as IEnvRepository;

describe("deploymentDate", () => {
  it("treats empty, .NET MinValue and unparsable dates as never deployed", () => {
    expect(deploymentDate(repo("a", ""))).toBeNull();
    expect(deploymentDate(repo("a", "0001-01-01T00:00:00"))).toBeNull();
    expect(deploymentDate(repo("a", "not a date"))).toBeNull();
    expect(deploymentDate(repo("a", "2026-11-30T10:00:00Z"))?.toISOString()).toBe(
      "2026-11-30T10:00:00.000Z",
    );
  });
});

describe("getAttentionItems", () => {
  it("is empty when every domain is verified and every repository deployed", () => {
    expect(
      getAttentionItems({
        isDisabled: false,
        domains: [domain("a.com", true)],
        repositories: [repo("web", "2026-11-30T10:00:00Z")],
      }),
    ).toEqual([]);
  });

  it("orders archived first, then domains, then repositories", () => {
    const items = getAttentionItems({
      isDisabled: true,
      domains: [domain("a.com", false), domain("b.com", false), domain("c.com", true)],
      repositories: [repo("web", ""), repo("api", "2026-11-30T10:00:00Z")],
    });
    expect(items.map((item) => item.id)).toEqual([
      "archived",
      "unverified-domains",
      "never-deployed",
    ]);
    expect(items[1].text).toEqual({
      key: "CONSOLE.ATTENTION_DOMAIN_UNVERIFIED_MANY",
      values: { count: 2, domain: "a.com" },
    });
    expect(items[2].text).toEqual({
      key: "CONSOLE.ATTENTION_NEVER_DEPLOYED_ONE",
      values: { repo: "web" },
    });
  });

  it("flags an environment with no repositories, but not while they load", () => {
    expect(
      getAttentionItems({ isDisabled: false, domains: [], repositories: [] }).map((i) => i.id),
    ).toEqual(["no-repositories"]);
    expect(getAttentionItems({ isDisabled: false, domains: [], repositories: undefined })).toEqual(
      [],
    );
  });
});

describe("getGlanceStats", () => {
  it("counts domains by state and type, and finds the latest deployment", () => {
    const stats = getGlanceStats(
      [
        domain("a.com", true),
        domain("b.com", false, "PlatformSubdomain"),
        domain("c.com", true, "PlatformSubdomain"),
      ],
      [repo("web", "2026-11-01T00:00:00Z"), repo("api", "2026-11-20T00:00:00Z"), repo("docs", "")],
    );
    expect(stats.domains).toEqual({ total: 3, verified: 2, pending: 1 });
    expect(stats.customDomains).toEqual({ total: 1, platform: 2 });
    expect(stats.repositories?.total).toBe(3);
    expect(stats.repositories?.deployed).toBe(2);
    expect(stats.repositories?.latest?.repoName).toBe("api");
  });

  it("leaves repository stats out while they load", () => {
    expect(getGlanceStats([], undefined).repositories).toBeUndefined();
  });
});

describe("greetingKey", () => {
  it("follows the board: morning, afternoon, evening", () => {
    expect(greetingKey(9)).toBe("CONSOLE.GOOD_MORNING");
    expect(greetingKey(12)).toBe("CONSOLE.GOOD_AFTERNOON");
    expect(greetingKey(18)).toBe("CONSOLE.GOOD_EVENING");
  });
});
