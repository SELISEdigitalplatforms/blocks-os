// Webhook sink for deploy/compose.replicas.yml, run with `mongosh --nodb` (mongosh is Node, so its http module is
// here and no other image is needed). Every request except GET /hits is recorded and answered 200;
// GET /hits?prefix=/path returns the recorded calls whose path starts with the prefix, oldest first.
const http = require("http")

const hits = []

http
  .createServer((req, res) => {
    const url = new URL(req.url, "http://sink")
    if (req.method === "GET" && url.pathname === "/hits") {
      const prefix = url.searchParams.get("prefix") || ""
      res.writeHead(200, { "content-type": "application/json" })
      res.end(JSON.stringify(hits.filter((h) => h.path.startsWith(prefix))))
      return
    }
    let size = 0
    req.on("data", (chunk) => {
      size += chunk.length
    })
    req.on("end", () => {
      hits.push({ method: req.method, path: url.pathname, at: new Date().toISOString(), size })
      res.writeHead(200, { "content-type": "application/json" })
      res.end('{"received":true}')
    })
  })
  .listen(8080, () => print("sink listening on 8080"))

// Keep the shell running: mongosh exits when the script ends. Its sleep() yields to the event loop, so the server
// keeps answering.
for (;;) sleep(3600 * 1000)
