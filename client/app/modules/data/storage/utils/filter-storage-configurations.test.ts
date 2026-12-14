import { describe, expect, it } from "vitest";
import type { IStorageConfiguration } from "@/modules/data/storage/models/storage.model";
import {
  filterStorageConfigurations,
  type StorageFilterValues,
} from "@/modules/data/storage/utils/filter-storage-configurations";

// Spec example 4: A (AWS), B (legacy Amazon), C (S3 Compatible), D (SFTP), E (unknown value).
const configs = [
  { name: "Alpha", storageStrategy: "AWS" },
  { name: "Beta", storageStrategy: "Amazon" },
  { name: "Gamma", storageStrategy: "S3Compatible" },
  { name: "Delta", storageStrategy: "SftpStorage" },
  { name: "Eps", storageStrategy: "weird" },
] as unknown as IStorageConfiguration[];

const names = (filters: Partial<StorageFilterValues>) =>
  filterStorageConfigurations(configs, { search: "", providers: [], types: [], ...filters }).map(
    (config) => config.name,
  );

describe("filterStorageConfigurations", () => {
  it("returns every configuration, Other included, when no filter is set", () => {
    expect(names({})).toEqual(["Alpha", "Beta", "Gamma", "Delta", "Eps"]);
  });

  describe("provider filter", () => {
    it("keeps AWS and legacy Amazon configurations under AWS", () => {
      expect(names({ providers: ["aws"] })).toEqual(["Alpha", "Beta"]);
    });

    it.each([
      ["sftp", ["Delta"]],
      ["s3compatible", ["Gamma"]],
      ["azure", []],
    ])("keeps exactly the %s configurations", (key, expected) => {
      expect(names({ providers: [key] })).toEqual(expected);
    });

    it("shows the union of several providers", () => {
      expect(names({ providers: ["aws", "azure"] })).toEqual(["Alpha", "Beta"]);
      expect(names({ providers: ["sftp", "s3compatible"] })).toEqual(["Gamma", "Delta"]);
    });

    it("hides Other configurations under any provider, even an 'other' value", () => {
      expect(names({ providers: ["aws", "azure", "sftp", "s3compatible"] })).not.toContain("Eps");
      expect(names({ providers: ["other"] })).toEqual([]);
    });

    it("no longer matches the raw stored values", () => {
      expect(names({ providers: ["Amazon"] })).toEqual([]);
      expect(names({ providers: ["SftpStorage"] })).toEqual([]);
    });
  });

  describe("search", () => {
    it("matches the displayed provider label, trimmed and case-insensitively", () => {
      expect(names({ search: "sftp" })).toEqual(["Delta"]);
      // "AWS S3 Compatible" contains "aws" too.
      expect(names({ search: " AWS " })).toEqual(["Alpha", "Beta", "Gamma"]);
      expect(names({ search: "other" })).toEqual(["Eps"]);
    });

    it("matches the name", () => {
      expect(names({ search: "gam" })).toEqual(["Gamma"]);
      expect(names({ search: "ALPHA" })).toEqual(["Alpha"]);
    });

    it("does not match on a raw stored value alone", () => {
      expect(names({ search: "SftpStorage" })).toEqual([]);
      expect(names({ search: "S3Compatible" })).toEqual([]);
      expect(names({ search: "weird" })).toEqual([]);
    });

    it("treats a whitespace-only term as no search", () => {
      expect(names({ search: "   " })).toHaveLength(5);
    });

    it("tolerates a configuration without a name", () => {
      const withoutName = [{ storageStrategy: "AWS" }] as unknown as IStorageConfiguration[];
      expect(
        filterStorageConfigurations(withoutName, { search: "aws", providers: [], types: [] }),
      ).toHaveLength(1);
    });
  });

  it("combines the provider filter and search", () => {
    expect(names({ providers: ["aws"], search: "beta" })).toEqual(["Beta"]);
    expect(names({ providers: ["aws"], search: "gamma" })).toEqual([]);
  });
});
