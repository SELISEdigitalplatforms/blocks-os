import type { IEnvRepository } from "@seliseblocks/genesis-os/models";
import type { IDomain } from "@/models/project.model";

/** Anchors on the overview page that attention items and glance rows jump to. */
export const OVERVIEW_ANCHORS = {
  domains: "project-domains",
  repositories: "project-repositories",
} as const;

export type AttentionTone = "warn" | "danger";

export type AttentionItem = {
  /** Stable id, so a dismissal survives refetches. */
  id: "archived" | "unverified-domains" | "no-repositories" | "never-deployed";
  area: "PROJECT" | "DOMAINS" | "REPOSITORIES";
  tone: AttentionTone;
  /** Translation key and values for the sentence. */
  text: { key: string; values?: Record<string, string | number> };
  action?: { key: string; anchor: string };
};

/** The server writes .NET's `DateTime.MinValue` for a repository that has never deployed. */
const NEVER_DEPLOYED = "0001-01-01T00:00:00";

export function deploymentDate(repo: Pick<IEnvRepository, "lastDeploymentDate">): Date | null {
  const value = repo.lastDeploymentDate;
  if (!value || value.startsWith(NEVER_DEPLOYED)) return null;
  const date = new Date(value);
  return Number.isNaN(date.getTime()) ? null : date;
}

/**
 * What on this project needs someone to act, most serious first. Built only from the
 * project and its repositories, never from guesses: an item appears when the data says so.
 * `repositories` is `undefined` while they load, so no repository item flashes in.
 */
export function getAttentionItems({
  isDisabled,
  domains,
  repositories,
}: {
  isDisabled: boolean;
  domains: IDomain[];
  repositories: IEnvRepository[] | undefined;
}): AttentionItem[] {
  const items: AttentionItem[] = [];

  if (isDisabled) {
    items.push({
      id: "archived",
      area: "PROJECT",
      tone: "danger",
      text: { key: "CONSOLE.ATTENTION_ARCHIVED" },
    });
  }

  const unverified = domains.filter((domain) => !domain.isDomainVerified);
  if (unverified.length > 0) {
    items.push({
      id: "unverified-domains",
      area: "DOMAINS",
      tone: "warn",
      text:
        unverified.length === 1
          ? {
              key: "CONSOLE.ATTENTION_DOMAIN_UNVERIFIED_ONE",
              values: { domain: unverified[0].domain },
            }
          : {
              key: "CONSOLE.ATTENTION_DOMAIN_UNVERIFIED_MANY",
              values: { count: unverified.length, domain: unverified[0].domain },
            },
      action: { key: "CONSOLE.REVIEW_DOMAINS", anchor: OVERVIEW_ANCHORS.domains },
    });
  }

  if (repositories) {
    const neverDeployed = repositories.filter((repo) => !deploymentDate(repo));
    if (repositories.length === 0) {
      items.push({
        id: "no-repositories",
        area: "REPOSITORIES",
        tone: "warn",
        text: { key: "CONSOLE.ATTENTION_NO_REPOSITORIES" },
        action: { key: "CONSOLE.VIEW_REPOSITORIES", anchor: OVERVIEW_ANCHORS.repositories },
      });
    } else if (neverDeployed.length > 0) {
      items.push({
        id: "never-deployed",
        area: "REPOSITORIES",
        tone: "warn",
        text:
          neverDeployed.length === 1
            ? {
                key: "CONSOLE.ATTENTION_NEVER_DEPLOYED_ONE",
                values: { repo: neverDeployed[0].repoName },
              }
            : {
                key: "CONSOLE.ATTENTION_NEVER_DEPLOYED_MANY",
                values: { count: neverDeployed.length },
              },
        action: { key: "CONSOLE.VIEW_REPOSITORIES", anchor: OVERVIEW_ANCHORS.repositories },
      });
    }
  }

  return items;
}

export type GlanceStats = {
  domains: { total: number; verified: number; pending: number };
  customDomains: { total: number; platform: number };
  /** `undefined` while repositories load. */
  repositories?: {
    total: number;
    deployed: number;
    latest: { repoName: string; date: Date } | null;
  };
};

export function getGlanceStats(
  domains: IDomain[],
  repositories: IEnvRepository[] | undefined,
): GlanceStats {
  const verified = domains.filter((domain) => domain.isDomainVerified).length;
  const custom = domains.filter((domain) => domain.domainType === "Custom").length;
  const platform = domains.filter((domain) => domain.domainType === "PlatformSubdomain").length;

  let repoStats: GlanceStats["repositories"];
  if (repositories) {
    let latest: { repoName: string; date: Date } | null = null;
    let deployed = 0;
    for (const repo of repositories) {
      const date = deploymentDate(repo);
      if (!date) continue;
      deployed += 1;
      if (!latest || date > latest.date) latest = { repoName: repo.repoName, date };
    }
    repoStats = { total: repositories.length, deployed, latest };
  }

  return {
    domains: { total: domains.length, verified, pending: domains.length - verified },
    customDomains: { total: custom, platform },
    repositories: repoStats,
  };
}

/** Morning before noon, afternoon before six, evening after: the board's greeting. */
export function greetingKey(hour: number) {
  if (hour < 12) return "CONSOLE.GOOD_MORNING";
  if (hour < 18) return "CONSOLE.GOOD_AFTERNOON";
  return "CONSOLE.GOOD_EVENING";
}
