/// <reference types="vite/client" />
import crypto from "node:crypto";
import fs from "fs";
import https from "node:https";
import path from "path";
import tailwindcss from "@tailwindcss/vite";
import react from "@vitejs/plugin-react";
import { defineConfig, loadEnv, type ProxyOptions } from "vite";
import { getRuntimeEnv } from "./app/lib/runtime-env";

function resolveDevHttps(): { cert: Buffer; key: Buffer } | undefined {
  const certPath = process.env.OS_SSL_CERT;
  const keyPath = process.env.OS_SSL_KEY;

  if (!certPath || !keyPath) {
    console.warn("[dev-https] OS_SSL_CERT / OS_SSL_KEY not set — serving HTTP.");
    return undefined;
  }
  if (!fs.existsSync(certPath) || !fs.existsSync(keyPath)) {
    console.warn(
      `[dev-https] cert/key file missing (cert=${certPath}, key=${keyPath}) — serving HTTP.`,
    );
    return undefined;
  }
  return { cert: fs.readFileSync(certPath), key: fs.readFileSync(keyPath) };
}

/**
 * Optional `BLOCKS_OS_PROXY_IP`: send the dev proxy's API traffic to that address while keeping
 * the target's hostname for TLS (SNI) and the Host header. Lets the page be served from a hostname
 * that /etc/hosts points at this machine (e.g. dev-os.blocksdevelopers.com:4000) while its /api
 * calls still reach the real server instead of looping back to localhost.
 */
function pinProxyTargetIp(
  proxy: Record<string, ProxyOptions>,
  targetUrl: string,
  ip: string,
): Record<string, ProxyOptions> {
  if (!ip) return proxy;
  const agent = new https.Agent({
    lookup: (_host, options, callback) =>
      options.all ? callback(null, [{ address: ip, family: 4 }]) : callback(null, ip, 4),
  });
  for (const entry of Object.values(proxy)) {
    if (entry.target === targetUrl) Object.assign(entry, { agent });
  }
  return proxy;
}

function sriForBuiltHtml() {
  return {
    name: "sri-for-built-html",
    apply: "build" as const,
    enforce: "post" as const,
    closeBundle() {
      const outDir = path.resolve(__dirname, "../server/src/Hosts/Api/wwwroot");
      const indexPath = path.join(outDir, "index.html");
      let html: string;
      try {
        html = fs.readFileSync(indexPath, "utf8");
      } catch {
        return; // build output not present
      }
      html = html.replace(
        /<(script|link)\b([^>]*?)(src|href)="([^"]+)"([^>]*)>/g,
        (full, tag, pre, attr, url, post) => {
          if (url.startsWith("http") || url.startsWith("//")) return full;
          if (url.includes("runtime-config.js")) return full; // placeholders rewritten at runtime
          if (full.includes("integrity=")) return full;
          const filePath = path.join(outDir, url.replace(/^\//, ""));
          let buf: Buffer;
          try {
            buf = fs.readFileSync(filePath);
          } catch {
            return full;
          }
          const hash = crypto.createHash("sha384").update(buf).digest("base64");
          const integrity = `sha384-${hash}`;
          if (tag === "script") {
            return `<script${pre}${attr}="${url}" integrity="${integrity}" crossorigin="anonymous"${post}>`;
          }
          // only stylesheet links need SRI
          if (!/\brel=["']stylesheet["']/.test(full) && !/\brel=stylesheet\b/.test(full)) {
            return full;
          }
          return `<link${pre}${attr}="${url}" integrity="${integrity}" crossorigin="anonymous"${post}>`;
        },
      );
      fs.writeFileSync(indexPath, html);
    },
  };
}

export default defineConfig(({ mode }) => {
  const env = loadEnv(mode, __dirname, "BLOCKS_");

  const apiProxyTarget = getRuntimeEnv("BLOCKS_OS_BASE_URL", env);
  const iamProxyTarget =
    getRuntimeEnv("BLOCKS_IAM_BASE_URL") || "https://dev-iam.blocksdevelopers.com";
  const httpsConfig = resolveDevHttps();

  return {
    envPrefix: ["BLOCKS_"],
    plugins: [react(), tailwindcss(), sriForBuiltHtml()],
    resolve: {
      alias: {
        "@": path.resolve(__dirname, "./app"),
        "@/layouts": path.resolve(__dirname, "./app/layouts"),
        "@/lib": path.resolve(__dirname, "./app/lib"),
        "@/test-utils": path.resolve(__dirname, "./app/test-utils"),
        "@/routes": path.resolve(__dirname, "./app/routes"),
        "@/hooks": path.resolve(__dirname, "./app/hooks"),
        "@/models": path.resolve(__dirname, "./app/models"),
        "@/constants": path.resolve(__dirname, "./app/constants"),
        "@/components": path.resolve(__dirname, "./app/components"),
        "@/pages": path.resolve(__dirname, "./app/pages"),
        "@/providers": path.resolve(__dirname, "./app/providers"),
        "@/services": path.resolve(__dirname, "./app/services"),
        "@/styles": path.resolve(__dirname, "./app/styles"),

        "@blocks-idp": path.resolve(__dirname, "./app/cross-modules/idp"),
        "@blocks-lmt": path.resolve(__dirname, "./app/cross-modules/lmt"),
        "@blocks-storage": path.resolve(__dirname, "./app/cross-modules/storage"),
        "@blocks-communication": path.resolve(__dirname, "./app/cross-modules/communication"),
        "@blocks-identifier": path.resolve(__dirname, "./app/cross-modules/identifier"),
        "@blocks-localization": path.resolve(__dirname, "./app/cross-modules/localization"),
        "@blocks-utilities": path.resolve(__dirname, "./app/cross-modules/utilities"),
        "@blocks-ai": path.resolve(__dirname, "./app/cross-modules/ai"),
      },
    },
    build: {
      outDir: "../server/src/Hosts/Api/wwwroot",
      emptyOutDir: true,
    },
    server: {
      host: true,
      port: 5000,
      strictPort: true,
      https: httpsConfig,
      allowedHosts: [
        "dev-cloud.seliseblocks.com",
        "localhost",
        ".seliseblocks.com",
        ".blocksdevelopers.com",
      ],
      proxy: pinProxyTargetIp(
        {
          "/dev-iam-proxy": {
            target: iamProxyTarget,
            changeOrigin: true,
            secure: true,
            rewrite: (path) => path.replace(/^\/dev-iam-proxy/, ""),
          },
          "/dev-idp-proxy": {
            target: iamProxyTarget,
            changeOrigin: true,
            secure: true,
            rewrite: (path) => path.replace(/^\/dev-idp-proxy/, ""),
          },
          "/api": {
            target: apiProxyTarget,
            changeOrigin: true,
            secure: false,
          },
          "/cloudbuild": {
            target: apiProxyTarget,
            changeOrigin: true,
            secure: false,
          },
          "/idp": {
            target: apiProxyTarget,
            changeOrigin: true,
            secure: false,
          },
          "/identifier": {
            target: apiProxyTarget,
            changeOrigin: true,
            secure: false,
          },
          "/communication": {
            target: apiProxyTarget,
            changeOrigin: true,
            secure: false,
          },
          "/cloudconfiguration": {
            target: apiProxyTarget,
            changeOrigin: true,
            secure: false,
          },
          "/uilm": { target: apiProxyTarget, changeOrigin: true, secure: false },
          "/utilities": {
            target: apiProxyTarget,
            changeOrigin: true,
            secure: false,
          },
          "/lmt": { target: apiProxyTarget, changeOrigin: true, secure: false },
          "/mfa": { target: apiProxyTarget, changeOrigin: true, secure: false },
          "/alert": { target: apiProxyTarget, changeOrigin: true, secure: false },
          "/blocksai-api": {
            target: apiProxyTarget,
            changeOrigin: true,
            secure: false,
          },
          "/studio": {
            target: apiProxyTarget,
            changeOrigin: true,
            secure: false,
          },
          "/uds": { target: apiProxyTarget, changeOrigin: true, secure: false },
        },
        apiProxyTarget,
        env.BLOCKS_OS_PROXY_IP ?? "",
      ),
    },
  };
});
