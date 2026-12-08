import fs from "fs";

/** The key-row limit of an import (blocks-os-net-react#305 §6.1 `MaxKeyRows`). */
export const IMPORT_KEY_LIMIT = 50_000;

/** The language every generated key has; the e2e Localization project always has it. */
const CULTURE = "en-US";

/**
 * Writes a minimal key CSV of `count` keys in `moduleName` (`ItemId,ModuleId,Module,KeyName,<culture>`),
 * one short row per key, so 50,001 keys stay near 2 MB. Generated at test time so the repository does
 * not carry large fixtures (spec §10).
 */
export function writeKeysCsv(filePath: string, count: number, moduleName: string) {
  const fd = fs.openSync(filePath, "w");
  try {
    fs.writeSync(fd, `ItemId,ModuleId,Module,KeyName,${CULTURE}\n`);
    const batch = 5_000;
    for (let start = 1; start <= count; start += batch) {
      const lines: string[] = [];
      for (let index = start; index < Math.min(start + batch, count + 1); index += 1) {
        lines.push(`,,${moduleName},k${index},v${index}`);
      }
      fs.writeSync(fd, `${lines.join("\n")}\n`);
    }
  } finally {
    fs.closeSync(fd);
  }
  return filePath;
}

/** Writes a key CSV one key over the import limit (50,001 keys) to `filePath` (spec §10 step 2). */
export function writeTooManyKeysFile(filePath: string, moduleName = "e2e-import-wizard") {
  return writeKeysCsv(filePath, IMPORT_KEY_LIMIT + 1, moduleName);
}

/**
 * Writes a CSV of exactly `bytes` bytes (a header and padding), for a size check the console makes
 * before any upload (spec §10 step 8).
 */
export function writeFileOfSize(filePath: string, bytes: number) {
  const header = `ItemId,ModuleId,Module,KeyName,${CULTURE}\n`;
  const fd = fs.openSync(filePath, "w");
  try {
    fs.writeSync(fd, header);
    const chunk = Buffer.alloc(1024 * 1024, "x");
    let left = bytes - Buffer.byteLength(header);
    while (left > 0) {
      const size = Math.min(left, chunk.length);
      fs.writeSync(fd, chunk, 0, size);
      left -= size;
    }
  } finally {
    fs.closeSync(fd);
  }
  return filePath;
}
