import { describe, expect, it } from "vitest";
import type {
  IDomainCertificate,
  IDomainCertificateItem,
  IDomainCertificatesResponse,
} from "@/models/domain-certificate.model";
import type { IDomain } from "@/models/project.model";
import {
  applyRecheck,
  attentionCopyText,
  attentionRows,
  attentionTone,
  displayHost,
  formatCertificateDate,
  formatCertificateDateTime,
  headlineText,
  isCheckableDomain,
  itemCheckedAt,
  itemCopyText,
  joinList,
  lockLabel,
  needsAttention,
  noteText,
  reasonText,
  rowStateText,
  rowSubtitle,
  toneOf,
  worseCertificate,
  worseState,
} from "./certificate-state";

const cert = (host: string, overrides: Partial<IDomainCertificate> = {}): IDomainCertificate => ({
  host,
  state: "valid",
  problem: null,
  expiresAt: "2027-02-21T03:12:00Z",
  daysRemaining: 73,
  issuer: "Let's Encrypt",
  servedFor: null,
  checkedAt: "2026-12-10T11:48:00Z",
  ...overrides,
});

const item = (
  domain: string,
  domainCertificate: IDomainCertificate,
  apiCertificate: IDomainCertificate,
): IDomainCertificateItem => ({
  domain,
  state: worseState(domainCertificate.state, apiCertificate.state),
  domainCertificate,
  apiCertificate,
});

const expiring = (host: string, days: number, expiresAt: string) =>
  cert(host, { state: "expiring", daysRemaining: days, expiresAt });

// E1: the domain certificate expires in 4 days, the API one is valid.
const townsquare = item(
  "https://app.townsquare11.com",
  expiring("app.townsquare11.com", 4, "2026-12-14T06:40:00Z"),
  cert("blocksapi.townsquare11.com"),
);

describe("certificate tones and ranks (§4, §6.4)", () => {
  it.each([
    ["valid", "grey"],
    ["unknown", "grey"],
    ["expiring", "amber"],
    ["expired", "red"],
    ["invalid", "red"],
  ] as const)("%s is %s", (state, tone) => {
    expect(toneOf(state)).toBe(tone);
    expect(needsAttention(state)).toBe(tone !== "grey");
  });

  it.each([
    ["valid", "unknown", "unknown"],
    ["unknown", "expiring", "expiring"],
    ["expiring", "expired", "expired"],
    ["invalid", "expired", "invalid"],
    ["expired", "invalid", "expired"],
  ] as const)("worse of %s and %s is %s (the domain's on a tie)", (domain, api, expected) => {
    expect(worseState(domain, api)).toBe(expected);
  });

  it("names the certificate the item state comes from", () => {
    expect(worseCertificate(townsquare).kind).toBe("domain");
    const apiExpired = item(
      "https://shop.clubmart.io",
      cert("shop.clubmart.io"),
      cert("blocksapi.clubmart.io", { state: "expired", daysRemaining: -8 }),
    );
    expect(worseCertificate(apiExpired).kind).toBe("api");
  });
});

describe("isCheckableDomain (C1, C18)", () => {
  it.each([
    [{ isDomainVerified: true, domainType: "Custom" }, true],
    [{ isDomainVerified: true, domainType: "Unspecified" }, true],
    [{ isDomainVerified: true, domainType: "PlatformSubdomain" }, false],
    [{ isDomainVerified: false, domainType: "Custom" }, false],
  ])("%o → %s", (domain, expected) => {
    expect(isCheckableDomain(domain as unknown as IDomain)).toBe(expected);
  });
});

describe("displayHost", () => {
  it.each([
    ["https://app.townsquare11.com", "app.townsquare11.com"],
    ["HTTP://app.townsquare11.com//", "app.townsquare11.com"],
    [" app.townsquare11.com/ ", "app.townsquare11.com"],
  ])("%s → %s", (stored, host) => {
    expect(displayHost(stored)).toBe(host);
  });
});

describe("attention list (H6, H7, C10, E8)", () => {
  const shared = cert("blocksapi.selise.club", {
    state: "expiring",
    daysRemaining: 5,
    expiresAt: "2026-12-15T00:30:00Z",
  });
  const items = [
    item("https://app.selise.club", cert("app.selise.club"), shared),
    townsquare,
    item(
      "https://shop.clubmart.io",
      cert("shop.clubmart.io", { state: "unknown", problem: "timeout", expiresAt: null }),
      cert("blocksapi.clubmart.io", {
        state: "expired",
        daysRemaining: -8,
        expiresAt: "2026-12-02T14:27:00Z",
      }),
    ),
    item("https://portal.selise.club", cert("portal.selise.club"), shared),
    item(
      "https://store.townsquare11.com",
      cert("store.townsquare11.com", {
        state: "invalid",
        problem: "name_mismatch",
        servedFor: ["*.slsblx.com"],
        expiresAt: "2027-01-30T08:15:00Z",
      }),
      cert("blocksapi.townsquare11.com"),
    ),
  ];

  it("lists each certificate once: red first by expiry, then expiring by expiry; no unknown", () => {
    const rows = attentionRows(items);

    expect(rows.map((row) => row.host)).toEqual([
      "blocksapi.clubmart.io",
      "store.townsquare11.com",
      "app.townsquare11.com",
      "blocksapi.selise.club",
    ]);
    expect(rows[3].domains).toEqual(["https://app.selise.club", "https://portal.selise.club"]);
    expect(rows[3].kind).toBe("api");
    expect(attentionTone(rows)).toBe("red");
  });

  it("is amber while every listed certificate only expires soon", () => {
    const rows = attentionRows([townsquare]);
    expect(rows).toHaveLength(1);
    expect(attentionTone(rows)).toBe("amber");
  });

  it("is empty when everything is valid or could not be checked (H13, C10)", () => {
    expect(
      attentionRows([
        item(
          "https://a.example.com",
          cert("a.example.com"),
          cert("blocksapi.example.com", { state: "unknown", problem: "dns" }),
        ),
      ]),
    ).toEqual([]);
  });

  it("orders rows with the same expiry by host", () => {
    const rows = attentionRows([
      item(
        "https://b.example.com",
        expiring("b.example.com", 3, "2026-12-13T00:00:00Z"),
        cert("x"),
      ),
      item(
        "https://a.example.com",
        expiring("a.example.com", 3, "2026-12-13T00:00:00Z"),
        cert("y"),
      ),
    ]);
    expect(rows.map((row) => row.host)).toEqual(["a.example.com", "b.example.com"]);
  });

  it("names the domains of a shared API host with the list format", () => {
    const rows = attentionRows(items);
    expect(rowSubtitle(rows[3])).toBe("API domain of app.selise.club and portal.selise.club");
    expect(rowSubtitle(rows[2])).toBe("Domain certificate");
    expect(joinList(["a", "b", "c"])).toBe("a, b and c");
  });

  it("gives each row its state line (canvas list rows)", () => {
    const rows = attentionRows(items);
    expect(rowStateText(rows[0].certificate)).toBe("Expired on Dec 2, 2026");
    expect(rowStateText(rows[1].certificate)).toBe("Not valid for this domain");
    expect(rowStateText(rows[2].certificate)).toBe("Expires in 4 days, on Dec 14, 2026");
    expect(rowStateText(expiring("a", 1, "2026-12-11T00:00:00Z"))).toBe(
      "Expires in 1 day, on Dec 11, 2026",
    );
    expect(rowStateText(expiring("a", 0, "2026-12-10T20:00:00Z"))).toBe(
      "Expires today, on Dec 10, 2026",
    );
  });

  it("copies the project and every listed certificate (H12)", () => {
    const rows = attentionRows(items);
    const lines = attentionCopyText("PROJECT-1", rows).split("\n");

    expect(lines).toHaveLength(5);
    expect(lines[0]).toBe("Project: PROJECT-1");
    expect(lines[1]).toBe(
      "shop.clubmart.io: API domain certificate blocksapi.clubmart.io expired on Dec 2, 2026, 14:27 UTC, issued by Let's Encrypt. Checked Dec 10, 2026, 11:48 UTC.",
    );
    expect(lines[4]).toContain(
      "app.selise.club and portal.selise.club: API domain certificate blocksapi.selise.club expires in 5 days",
    );
  });
});

describe("applyRecheck (H11, Q6)", () => {
  const shared = cert("blocksapi.selise.club", {
    state: "expiring",
    daysRemaining: 2,
    expiresAt: "2026-12-12T00:00:00Z",
  });
  const current: IDomainCertificatesResponse = {
    isSuccess: true,
    errors: null,
    warningDays: 5,
    domains: [
      item("https://app.selise.club", cert("app.selise.club"), shared),
      item("https://portal.selise.club", cert("portal.selise.club"), shared),
      townsquare,
    ],
  };

  it("replaces the domain's entry and the API certificate of entries sharing its API host", () => {
    const renewed = cert("blocksapi.selise.club", { checkedAt: "2026-12-10T12:00:00Z" });
    const fresh: IDomainCertificatesResponse = {
      isSuccess: true,
      errors: null,
      warningDays: 5,
      domains: [item("https://app.selise.club", cert("app.selise.club"), renewed)],
    };

    const next = applyRecheck(current, fresh);

    expect(next.domains[0]).toBe(fresh.domains[0]);
    expect(next.domains[1].apiCertificate).toBe(renewed);
    expect(next.domains[1].state).toBe("valid");
    expect(next.domains[2]).toBe(townsquare);
    expect(current.domains[1].state).toBe("expiring");
  });

  it("keeps the data when the answer holds no domain", () => {
    expect(applyRecheck(current, { ...current, domains: [] })).toBe(current);
  });
});

describe("popover text (H5, C10)", () => {
  it.each([
    [cert("a"), "Valid"],
    [expiring("a", 4, "2026-12-14T06:40:00Z"), "Expires in 4 days"],
    [expiring("a", 1, "2026-12-11T06:40:00Z"), "Expires in 1 day"],
    [expiring("a", 0, "2026-12-10T20:00:00Z"), "Expires today"],
    [cert("a", { state: "expired" }), "Expired"],
    [cert("a", { state: "invalid", problem: "name_mismatch" }), "Not valid for this domain"],
    [cert("a", { state: "invalid", problem: "untrusted" }), "Not trusted by browsers"],
    [cert("a", { state: "invalid", problem: "not_yet_valid" }), "Not valid yet"],
    [cert("a", { state: "unknown", problem: "timeout" }), "Couldn't check"],
  ])("headline %#", (certificate, text) => {
    expect(headlineText(certificate)).toBe(text);
  });

  it.each([
    ["timeout", "No answer within 5 seconds"],
    ["refused", "Connection refused"],
    ["dns", "The domain doesn't resolve"],
    ["not_public", "The domain points to a private address"],
    ["handshake_failed", "The secure connection failed"],
  ] as const)("reason %s", (problem, text) => {
    expect(reasonText(cert("a", { state: "unknown", problem }))).toBe(text);
  });

  it("formats dates in UTC through formatUiDate (Q3)", () => {
    expect(formatCertificateDateTime("2026-12-14T06:40:00Z")).toBe("Dec 14, 2026, 06:40 UTC");
    expect(formatCertificateDate("2026-12-14T06:40:00Z")).toBe("Dec 14, 2026");
  });

  it("writes the note for the worse certificate", () => {
    expect(noteText(townsquare)).toBe(
      "The domain certificate should have renewed automatically. Contact Blocks support so we can renew it before Dec 14, 2026.",
    );
    expect(
      noteText(
        item(
          "https://a.x",
          cert("a.x", { state: "expired" }),
          cert("blocksapi.x", { state: "invalid" }),
        ),
      ),
    ).toBe(
      "The domain certificate should have renewed automatically. Browsers show a warning on this domain. Contact Blocks support.",
    );
    expect(
      noteText(item("https://a.x", cert("a.x"), cert("blocksapi.x", { state: "expired" }))),
    ).toBe(
      "The API domain certificate should have renewed automatically. Apps on this domain can't reach Blocks until it's fixed. Contact Blocks support.",
    );
    expect(
      noteText(
        item("https://a.x", cert("a.x", { state: "invalid", problem: "untrusted" }), cert("b")),
      ),
    ).toBe(
      "Browsers show a warning on this domain. Contact Blocks support so we can issue its certificate.",
    );
    expect(noteText(item("https://a.x", cert("a.x"), cert("b", { state: "unknown" })))).toBeNull();
  });

  it("names the domain and the state in the lock's label (§4 Accessibility)", () => {
    expect(lockLabel("app.townsquare11.com", townsquare)).toBe(
      "Certificates for app.townsquare11.com: domain certificate expires in 4 days. Show details",
    );
    expect(lockLabel("a.x", item("https://a.x", cert("a.x"), cert("b")))).toBe(
      "Certificates for a.x: both valid. Show details",
    );
    expect(
      lockLabel("a.x", item("https://a.x", cert("a.x"), expiring("b", 0, "2026-12-10T20:00:00Z"))),
    ).toBe("Certificates for a.x: API domain certificate expires today. Show details");
    expect(
      lockLabel("a.x", item("https://a.x", cert("a.x"), cert("b", { state: "expired" }))),
    ).toBe("Certificates for a.x: API domain certificate expired. Show details");
    expect(
      lockLabel("a.x", item("https://a.x", cert("a.x", { state: "invalid" }), cert("b"))),
    ).toBe("Certificates for a.x: domain certificate isn't valid. Show details");
    expect(
      lockLabel("a.x", item("https://a.x", cert("a.x"), cert("b", { state: "unknown" }))),
    ).toBe("Certificates for a.x: couldn't check. Show details");
    expect(lockLabel("a.x", undefined)).toBe(
      "Certificates for a.x: couldn't check the certificates right now. Show details",
    );
  });
});

describe("Copy details (H12, §4 format)", () => {
  it("matches the spec's example", () => {
    expect(itemCopyText("PROJECT-1", townsquare)).toBe(
      [
        "Project: PROJECT-1",
        "app.townsquare11.com: domain certificate app.townsquare11.com expires in 4 days (Dec 14, 2026, 06:40 UTC), issued by Let's Encrypt. Checked Dec 10, 2026, 11:48 UTC.",
        "app.townsquare11.com: API domain certificate blocksapi.townsquare11.com valid until Feb 21, 2027, 03:12 UTC, issued by Let's Encrypt. Checked Dec 10, 2026, 11:48 UTC.",
      ].join("\n"),
    );
  });

  it.each([
    [
      cert("a.x", {
        state: "invalid",
        problem: "name_mismatch",
        servedFor: ["*.slsblx.com", "b.y"],
      }),
      "a.x: domain certificate a.x isn't valid for this domain (served for *.slsblx.com, b.y), issued by Let's Encrypt.",
    ],
    [
      cert("a.x", { state: "invalid", problem: "untrusted" }),
      "a.x: domain certificate a.x isn't trusted by browsers, issued by Let's Encrypt.",
    ],
    [
      cert("a.x", { state: "invalid", problem: "not_yet_valid" }),
      "a.x: domain certificate a.x isn't valid yet, issued by Let's Encrypt.",
    ],
    [
      cert("a.x", { state: "unknown", problem: "not_public", expiresAt: null, issuer: null }),
      "a.x: domain certificate a.x couldn't be checked: The domain points to a private address.",
    ],
    [
      expiring("a.x", 0, "2026-12-10T20:00:00Z"),
      "a.x: domain certificate a.x expires today (Dec 10, 2026, 20:00 UTC), issued by Let's Encrypt.",
    ],
  ])("line %#", (certificate, start) => {
    const line = itemCopyText("P", item("https://a.x", certificate, cert("b"))).split("\n")[1];
    expect(line.startsWith(start)).toBe(true);
    expect(line.endsWith("Checked Dec 10, 2026, 11:48 UTC.")).toBe(true);
  });

  it("uses the older check for 'Checked'", () => {
    const older = item(
      "https://a.x",
      cert("a.x", { checkedAt: "2026-12-10T12:00:00Z" }),
      cert("b", { checkedAt: "2026-12-10T11:00:00Z" }),
    );
    expect(itemCheckedAt(older)).toBe("2026-12-10T11:00:00Z");
    expect(itemCheckedAt(townsquare)).toBe("2026-12-10T11:48:00Z");
  });
});
