/**
 * Shared helpers for the two-replica suite (deploy/compose.replicas.yml): the stack's addresses, `docker compose`
 * calls, and RS256 tokens minted with the per-run key global-setup.ts made (Genesis's real JwtBearer checks them
 * against the certificate it reads from Redis). Test values only; no IAM and no credentials.
 */
import { execFile, execFileSync } from "child_process";
import crypto from "crypto";
import fs from "fs";
import path from "path";

export const repoRoot = path.resolve(__dirname, "../..");
export const composeFile = path.join(repoRoot, "deploy/compose.replicas.yml");
export const envFile = path.join(repoRoot, "deploy/compose.replicas.env.example");
export const runDir = path.join(__dirname, "../.replicas-run");

export const tenantId = process.env.REPLICAS_TENANT_ID ?? "REPLICASTENANT0001";
export const rootDb = process.env.REPLICAS_ROOT_DB ?? "blocks_replicas";
const proxyPort = Number(process.env.REPLICAS_PROXY_PORT ?? "18080");
export const issuer = "https://iam.replicas.test";
export const audience = "https://replicas.test";
export const certificatePassword = "replicas-test";

/** The proxy (round-robin) and each replica directly. */
export const bases = {
  proxy: `http://127.0.0.1:${proxyPort}`,
  api1: `http://127.0.0.1:${proxyPort + 1}`,
  api2: `http://127.0.0.1:${proxyPort + 2}`,
} as const;

/** Runs `docker compose` against the replicas stack and returns stdout. */
export function compose(args: string[], input?: string | Buffer): string {
  return execFileSync("docker", ["compose", "-f", composeFile, "--env-file", envFile, ...args], {
    input,
    encoding: "utf8",
    maxBuffer: 256 * 1024 * 1024,
    stdio: ["pipe", "pipe", "pipe"],
  });
}

/** Evaluates a mongosh function body in a database (the root one by default) and returns its result as JSON. */
export function mongoEval<T>(script: string, database: string = rootDb): T {
  const out = compose([
    "exec",
    "-T",
    "mongo",
    "mongosh",
    "--quiet",
    `mongodb://localhost:27017/${database}`,
    "--eval",
    `print(EJSON.stringify((() => { ${script} })(), { relaxed: true }))`,
  ]);
  return JSON.parse(out.trim().split("\n").pop() ?? "null") as T;
}

/** The webhook sink (deploy/replicas/sink.js): from the host, and from inside the compose network. */
export const sink = {
  host: `http://127.0.0.1:${process.env.REPLICAS_SINK_PORT ?? "18083"}`,
  network: "http://sink:8080",
} as const;

/** A call the sink recorded. */
export type SinkHit = { method: string; path: string; at: string; size: number };

/** The calls the sink recorded under a path prefix, oldest first. */
export async function sinkHits(prefix: string): Promise<SinkHit[]> {
  const response = await fetch(`${sink.host}/hits?prefix=${encodeURIComponent(prefix)}`);
  return (await response.json()) as SinkHit[];
}

/** One reading of a Redis key: Redis's clock (seconds), the value ("" when absent) and its PTTL in ms (-2: absent). */
export type LeaseSample = { at: number; holder: string; pttlMs: number };

/**
 * Reads a Redis key every 500 ms for `seconds`, inside the redis container (one `docker compose exec` for the whole
 * run, so the interval holds). Resolves when the run ends.
 */
export function sampleRedisKey(key: string, seconds: number): Promise<LeaseSample[]> {
  const count = Math.ceil(seconds * 2);
  const lua =
    "local t = redis.call('TIME') " +
    "return t[1] .. '.' .. string.format('%06d', tonumber(t[2])) .. '|' .. (redis.call('GET', KEYS[1]) or '') .. '|' .. redis.call('PTTL', KEYS[1])";
  const loop = `i=0; while [ $i -lt ${count} ]; do redis-cli --raw EVAL "${lua}" 1 '${key}'; sleep 0.5; i=$((i+1)); done`;
  return new Promise((resolve, reject) => {
    execFile(
      "docker",
      [
        "compose",
        "-f",
        composeFile,
        "--env-file",
        envFile,
        "exec",
        "-T",
        "redis",
        "sh",
        "-c",
        loop,
      ],
      { maxBuffer: 64 * 1024 * 1024, timeout: (seconds + 60) * 1000 },
      (error, stdout) => {
        if (error) return reject(error);
        resolve(
          stdout
            .split("\n")
            .filter((line) => line.includes("|"))
            .map((line) => {
              const [at, holder, pttl] = line.split("|");
              return { at: Number(at), holder, pttlMs: Number(pttl) };
            }),
        );
      },
    );
  });
}

/** The hostname (short container id) of each running container of a compose service. */
export function hostnames(service: string): string[] {
  return compose(["ps", "-q", service])
    .split("\n")
    .filter(Boolean)
    .map((id) => id.slice(0, 12));
}

/** Grants the permission resource in the tenant's database (a Permissions row, as Api.Tests' HostCookieTests does). */
export function grant(resources: string[]): void {
  const rows = JSON.stringify(resources);
  mongoEval(
    `for (const r of ${rows}) { db.Permissions.replaceOne({ Resource: r, OrganizationId: "default" }, { Resource: r, OrganizationId: "default" }, { upsert: true }) } return true`,
  );
}

const base64url = (data: Buffer | string) => Buffer.from(data).toString("base64url");

/** An RS256 token for the test tenant, signed with this run's key, carrying the given permissions. */
export function mintToken(userId: string, permissions: string[] = []): string {
  const key = fs.readFileSync(path.join(runDir, "key.pem"), "utf8");
  const der = new crypto.X509Certificate(fs.readFileSync(path.join(runDir, "cert.pem"))).raw;
  const thumbprint = crypto.createHash("sha1").update(der).digest();
  const now = Math.floor(Date.now() / 1000);
  const header = {
    alg: "RS256",
    typ: "JWT",
    kid: thumbprint.toString("hex").toUpperCase(),
    x5t: base64url(thumbprint),
  };
  const payload = {
    iss: issuer,
    aud: audience,
    nbf: now - 60,
    iat: now - 60,
    exp: now + 30 * 60,
    sub: userId,
    user_id: userId,
    tenant_id: tenantId,
    ...(permissions.length ? { permissions } : {}),
  };
  const signingInput = `${base64url(JSON.stringify(header))}.${base64url(JSON.stringify(payload))}`;
  const signature = crypto.sign("RSA-SHA256", Buffer.from(signingInput), key);
  return `${signingInput}.${base64url(signature)}`;
}

/** Headers for a call as the test tenant. */
export function authHeaders(token: string): Record<string, string> {
  return { Authorization: `Bearer ${token}`, "x-blocks-key": tenantId };
}

/** JSON with volatile fields removed, so the two replicas' answers can be compared. */
export function normalise(body: string): unknown {
  let value: unknown;
  try {
    value = JSON.parse(body);
  } catch {
    return body;
  }
  const volatile = new Set([
    "traceId",
    "TraceId",
    "requestId",
    "RequestId",
    "timestamp",
    "Timestamp",
  ]);
  const walk = (v: unknown): unknown => {
    if (Array.isArray(v)) return v.map(walk);
    if (v && typeof v === "object") {
      return Object.fromEntries(
        Object.entries(v as Record<string, unknown>)
          .filter(([k]) => !volatile.has(k))
          .sort(([a], [b]) => a.localeCompare(b))
          .map(([k, x]) => [k, walk(x)]),
      );
    }
    return v;
  };
  return walk(value);
}
