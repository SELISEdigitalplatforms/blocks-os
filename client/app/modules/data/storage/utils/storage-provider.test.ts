import { describe, expect, it } from "vitest";
import {
  STORAGE_PROVIDER_FILTER_KEYS,
  getStorageDisplayName,
  getStorageProvider,
  getStorageProviderLabel,
} from "@/modules/data/storage/utils/storage-provider";

const ORANGE = "bg-orange-100 text-orange-600 dark:bg-orange-900/20 dark:text-orange-400";
const NEUTRAL = "bg-muted text-muted-foreground";

describe("getStorageProvider", () => {
  it.each([
    ["AWS", "aws", "AWS", "amazon", ORANGE],
    ["Amazon", "aws", "AWS", "amazon", ORANGE],
    [
      "Azure",
      "azure",
      "Azure",
      "azure",
      "bg-blue-100 text-blue-600 dark:bg-blue-900/20 dark:text-blue-400",
    ],
    [
      "S3Compatible",
      "s3compatible",
      "AWS S3 Compatible",
      "amazon",
      "bg-purple-100 text-purple-600 dark:bg-purple-900/20 dark:text-purple-400",
    ],
    [
      "SftpStorage",
      "sftp",
      "SFTP",
      "sftp",
      "bg-green-100 text-green-600 dark:bg-green-900/20 dark:text-green-400",
    ],
  ])("maps %s to %s / %s", (value, key, label, icon, colorClass) => {
    expect(getStorageProvider(value)).toEqual({
      key,
      label,
      icon,
      colorClass,
      rawValue: value,
      isOther: false,
    });
  });

  it.each(["aws", "aws-x", "Sftp", "amazon", "constructor", "toString"])(
    "labels the unknown value %s as Other with the neutral icon",
    (value) => {
      expect(getStorageProvider(value)).toEqual({
        key: "other",
        label: "Other",
        icon: "other",
        colorClass: NEUTRAL,
        rawValue: value,
        isOther: true,
      });
    },
  );

  it.each([
    ["an empty value", ""],
    ["null", null],
    ["undefined", undefined],
  ])("labels %s as Other with an empty raw value", (_, value) => {
    const provider = getStorageProvider(value);
    expect(provider.key).toBe("other");
    expect(provider.label).toBe("Other");
    expect(provider.isOther).toBe(true);
    expect(provider.rawValue).toBe("");
  });

  it("never falls back to SFTP", () => {
    const values = ["AWS", "Amazon", "Azure", "S3Compatible", "Sftp", "sftp", "SFTP", "", "x"];
    for (const value of values) {
      expect(getStorageProvider(value).label).not.toBe("SFTP");
    }
    expect(getStorageProvider("SftpStorage").label).toBe("SFTP");
  });
});

describe("getStorageProviderLabel", () => {
  it("returns the English label of each key", () => {
    expect(STORAGE_PROVIDER_FILTER_KEYS.map(getStorageProviderLabel)).toEqual([
      "AWS",
      "Azure",
      "SFTP",
      "AWS S3 Compatible",
    ]);
    expect(getStorageProviderLabel("other")).toBe("Other");
  });
});

describe("getStorageDisplayName", () => {
  it("uses the configuration name", () => {
    expect(getStorageDisplayName({ name: "My bucket", storageStrategy: "AWS" })).toBe("My bucket");
  });

  it("keeps the name as stored, including surrounding spaces", () => {
    expect(getStorageDisplayName({ name: " My bucket ", storageStrategy: "AWS" })).toBe(
      " My bucket ",
    );
  });

  it.each([
    ["empty", ""],
    ["whitespace-only", "   "],
    ["null", null],
    ["missing", undefined],
  ])("falls back to the provider label for a %s name", (_, name) => {
    expect(getStorageDisplayName({ name, storageStrategy: "AWS" })).toBe("AWS");
    expect(getStorageDisplayName({ name, storageStrategy: "weird" })).toBe("Other");
  });
});
