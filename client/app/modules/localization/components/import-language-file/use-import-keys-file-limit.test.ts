import { renderHook } from "@testing-library/react";
import { beforeEach, describe, expect, it, vi } from "vitest";
import type { IStorageConfiguration } from "@blocks-storage/models/storage.model";

const mocks = vi.hoisted(() => ({ configurations: vi.fn() }));
vi.mock("@blocks-storage/hooks/use-storage-configuration", () => ({
  useGetStorageConfigurations: () => mocks.configurations(),
}));

import {
  IMPORT_KEYS_MAX_FILE_SIZE,
  importKeysFileLimit,
  useImportKeysFileLimit,
} from "./use-import-keys-file-limit";

const MB = 1024 * 1024;
const configuration = (name: string, maxFileSizeInBytes?: number) =>
  ({ name, maxFileSizeInBytes }) as IStorageConfiguration;

describe("importKeysFileLimit (#305 §6.9, H10)", () => {
  it("is 49 MB, one constant", () => {
    expect(IMPORT_KEYS_MAX_FILE_SIZE).toBe(49 * MB);
  });

  it("takes a smaller Default storage limit (5 MB)", () => {
    expect(importKeysFileLimit([configuration("Default", 5 * MB)])).toEqual({
      maxBytes: 5 * MB,
      storageBytes: 5 * MB,
      storageBound: true,
    });
  });

  it.each([undefined, 0, -1])("uses Storage's 5 MB default for a size of %s", (size) => {
    expect(importKeysFileLimit([configuration("Default", size)]).maxBytes).toBe(5 * MB);
  });

  it("keeps 49 MB for a 100 MB storage limit, and caps the storage limit at 100 MB", () => {
    expect(importKeysFileLimit([configuration("Default", 100 * MB)])).toEqual({
      maxBytes: 49 * MB,
      storageBytes: 100 * MB,
      storageBound: false,
    });
    expect(importKeysFileLimit([configuration("Default", 500 * MB)]).storageBytes).toBe(100 * MB);
  });

  it("keeps 49 MB when the configurations are unreadable or have no Default", () => {
    const unknown = { maxBytes: 49 * MB, storageBytes: null, storageBound: false };
    expect(importKeysFileLimit(null)).toEqual(unknown);
    expect(importKeysFileLimit(undefined)).toEqual(unknown);
    expect(importKeysFileLimit([configuration("Archive", MB)])).toEqual(unknown);
  });
});

describe("useImportKeysFileLimit", () => {
  beforeEach(() => mocks.configurations.mockReset());

  it("reads the project's configurations", () => {
    mocks.configurations.mockReturnValue({
      data: [configuration("Default", 5 * MB)],
      isError: false,
    });
    expect(renderHook(() => useImportKeysFileLimit()).result.current.maxBytes).toBe(5 * MB);
  });

  it("falls back to 49 MB when they cannot be read (403)", () => {
    mocks.configurations.mockReturnValue({
      data: [configuration("Default", 5 * MB)],
      isError: true,
    });
    expect(renderHook(() => useImportKeysFileLimit()).result.current).toEqual({
      maxBytes: 49 * MB,
      storageBytes: null,
      storageBound: false,
    });
  });
});
