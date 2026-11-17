/**
 * Before the two-replica suite: waits for both Api replicas and the proxy, makes a fresh RSA key and self-signed
 * certificate for this run (openssl), and stores the certificate where Genesis looks first for the tenant's
 * token-signing certificate (Redis `tetocertpublic::<tenant>`, PKCS#12 with the tenant's certificate password), as
 * Api.Tests' ApiFactory does. The key stays in e2e/.replicas-run (git-ignored) for the run.
 */
import { execFileSync } from "child_process";
import fs from "fs";
import path from "path";
import { bases, certificatePassword, compose, runDir, tenantId } from "./support";

async function waitFor(url: string, timeoutMs: number): Promise<void> {
  const deadline = Date.now() + timeoutMs;
  let last = "";
  while (Date.now() < deadline) {
    try {
      const response = await fetch(url);
      if (response.ok) return;
      last = `HTTP ${response.status}`;
    } catch (error) {
      last = String(error);
    }
    await new Promise((resolve) => setTimeout(resolve, 2000));
  }
  throw new Error(
    `${url} did not answer in ${timeoutMs} ms (${last}). Is deploy/compose.replicas.yml up?`,
  );
}

export default async function globalSetup(): Promise<void> {
  await Promise.all(Object.values(bases).map((base) => waitFor(`${base}/health`, 180_000)));

  fs.rmSync(runDir, { recursive: true, force: true });
  fs.mkdirSync(runDir, { recursive: true });
  const key = path.join(runDir, "key.pem");
  const cert = path.join(runDir, "cert.pem");
  const pfx = path.join(runDir, "cert.pfx");
  execFileSync(
    "openssl",
    [
      "req",
      "-x509",
      "-newkey",
      "rsa:2048",
      "-nodes",
      "-keyout",
      key,
      "-out",
      cert,
      "-days",
      "2",
      "-subj",
      "/CN=replicas-token-signing",
    ],
    { stdio: "pipe" },
  );
  execFileSync(
    "openssl",
    [
      "pkcs12",
      "-export",
      "-inkey",
      key,
      "-in",
      cert,
      "-out",
      pfx,
      "-passout",
      `pass:${certificatePassword}`,
    ],
    { stdio: "pipe" },
  );

  // -x: the value is stdin, byte for byte.
  compose(
    ["exec", "-T", "redis", "redis-cli", "-x", "SET", `tetocertpublic::${tenantId}`],
    fs.readFileSync(pfx),
  );
}
