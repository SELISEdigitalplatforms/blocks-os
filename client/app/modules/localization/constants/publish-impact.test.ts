import "@/modules/localization/i18n";
import { describe, expect, it } from "vitest";
import {
  PUBLISH_IMPACT,
  PUBLISH_IMPACT_ACTIONS,
  needsPublish,
  withPublishReminder,
} from "./publish-impact";

describe("constants/publish-impact", () => {
  it("lists exactly the 16 console actions that need a publish (SPEC19 §3 rows 1–16)", () => {
    expect(Object.keys(PUBLISH_IMPACT).sort()).toEqual(
      [
        "key.create",
        "key.save",
        "key.edit-translation",
        "key.bulk-edit",
        "key.delete",
        "key.bulk-delete",
        "key.translate",
        "key.bulk-translate",
        "key.translate-all",
        "key.import",
        "key.revert",
        "module.create",
        "module.rename",
        "module.delete",
        "language.add",
        "language.delete",
      ].sort(),
    );
    expect(PUBLISH_IMPACT_ACTIONS).toHaveLength(16);
    expect(new Set(Object.values(PUBLISH_IMPACT))).toEqual(new Set(["needs-publish"]));
  });

  it.each([
    "key.routes",
    "key.glossary-tag",
    "module.tag-glossary",
    "language.set-default",
    "key.export",
    "glossary.save",
    "webhook.save",
  ])("leaves %s (no effect on the language files) out", (action) => {
    expect(needsPublish(action)).toBe(false);
  });

  it("ends a success description with the publish reminder", () => {
    expect(withPublishReminder("Language key added")).toBe(
      "Language key added. Publish changes to update the language files.",
    );
    expect(withPublishReminder("")).toBe("Publish changes to update the language files.");
  });
});
