import { describe, expect, it } from "vitest";
import type { PreviewRow } from "@/components/import-review";
import {
  editorText,
  organizationNotFound,
  scheduleDiffLines,
  withLineEdit,
  withLineReset,
} from "@/modules/logic/scheduler/utils/schedule-diff";

const row = (overrides: Partial<PreviewRow> = {}): PreviewRow => ({
  key: "0",
  name: "Nightly sync",
  status: "changed",
  warnings: [],
  requires: [],
  fields: [
    { field: "webhook.url", fileValue: "https://b.example" },
    { field: "webhook.headers", fileValue: { "X-Trace": "on" } },
    {
      field: "organizationId",
      fileValue: "org-1",
      options: [{ value: "org-1", label: "Org one" }],
    },
  ],
  ...overrides,
});

const current = {
  name: "Nightly sync",
  organizationId: "org-1",
  webhook: { url: "https://a.example", headers: { Authorization: "Bearer x" } },
  tags: [],
};
const incoming = {
  name: "Nightly sync",
  organizationId: "org-1",
  webhook: { url: "https://b.example", headers: { "X-Trace": "on" } },
  tags: [],
};

const byKey = (lines: ReturnType<typeof scheduleDiffLines>) =>
  Object.fromEntries(lines.map((line) => [line.key, line]));

describe("scheduleDiffLines", () => {
  it("marks each line same, changed, added or removed, one line per header, and leaves out empty values", () => {
    const lines = byKey(scheduleDiffLines(row(), current, incoming, {}));
    expect(lines.name.kind).toBe("same");
    expect(lines["webhook.url"]).toMatchObject({
      kind: "changed",
      before: "https://a.example",
      after: "https://b.example",
      field: "webhook.url",
    });
    expect(lines["webhook.headers.Authorization"]).toMatchObject({ kind: "removed", after: null });
    expect(lines["webhook.headers.X-Trace"]).toMatchObject({
      kind: "added",
      before: null,
      header: "X-Trace",
      field: "webhook.headers",
    });
    expect(lines.tags).toBeUndefined();
  });

  it("shows the organization by name, and a new schedule as all added lines", () => {
    const lines = scheduleDiffLines(row({ status: "new" }), null, incoming, {});
    expect(lines.every((line) => line.kind === "added" && line.before === null)).toBe(true);
    expect(byKey(lines).organizationId.after).toBe("Org one");
  });

  it("an edit shows as the after value and is marked edited; a line that is not a Check field cannot be edited", () => {
    const lines = byKey(
      scheduleDiffLines(row(), current, incoming, { "webhook.url": "https://c.example" }),
    );
    expect(lines["webhook.url"]).toMatchObject({ after: "https://c.example", edited: true });
    expect(lines.name.field).toBeUndefined();
  });
});

describe("header edits", () => {
  const header = () =>
    byKey(scheduleDiffLines(row(), current, incoming, {}))["webhook.headers.X-Trace"];

  it("an edit rewrites the headers JSON with the one value changed", () => {
    const [field, draft] = withLineEdit(header(), "off", incoming, {});
    expect(field).toBe("webhook.headers");
    expect(JSON.parse(draft)).toEqual({ "X-Trace": "off" });
    expect(editorText(header(), row(), incoming, { [field]: draft })).toBe("off");
  });

  it("Use file value drops the draft when no other header was changed", () => {
    const [, draft] = withLineEdit(header(), "off", incoming, {});
    expect(withLineReset(header(), incoming, { "webhook.headers": draft })).toBeUndefined();
  });
});

describe("organizationNotFound", () => {
  it("is the field while its warning stands and nothing was chosen", () => {
    const missing = row({
      fields: [
        {
          field: "organizationId",
          fileValue: "org-7",
          warning: { code: "ORGANIZATION_NOT_FOUND", field: "organizationId" },
        },
      ],
    });
    expect(organizationNotFound(missing, {})?.field).toBe("organizationId");
    expect(organizationNotFound(missing, { organizationId: "org-1" })).toBeUndefined();
  });
});
