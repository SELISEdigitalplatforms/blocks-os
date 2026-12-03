import fs from "fs";

/** The key-row limit of an import (SPEC20 §6.1). */
export const IMPORT_KEY_LIMIT = 20_000;

/**
 * Writes a JSON key file one key over the import limit (20,001 keys) to `filePath`. Generated at test
 * time so the repository does not carry a large fixture (SPEC21 §10).
 */
export function writeTooManyKeysFile(filePath: string, moduleName = "e2e-import-wizard") {
  const keys = Array.from({ length: IMPORT_KEY_LIMIT + 1 }, (_, index) => ({
    Module: moduleName,
    KeyName: `too-many.${index + 1}`,
    Resources: [{ Culture: "en-US", Value: `Value ${index + 1}` }],
  }));
  fs.writeFileSync(filePath, JSON.stringify(keys));
  return filePath;
}
