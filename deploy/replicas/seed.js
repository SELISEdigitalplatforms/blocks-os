// mongosh seed for deploy/compose.replicas.yml: the service secret document and one test tenant. Idempotent.
// Test values only. The tenant's token-signing certificate is not here: e2e/replicas/global-setup.ts makes one per run
// and writes it to Redis (tetocertpublic::<tenant>), where Genesis looks first; PublicCertificatePath is never fetched.
const rootDb = process.env.REPLICAS_ROOT_DB || "blocks_replicas"
const tenantId = process.env.REPLICAS_TENANT_ID || "REPLICASTENANT0001"
const proxyPort = Number(process.env.REPLICAS_PROXY_PORT || "18080")
const root = db.getSiblingDB(rootDb)

const origins = []
for (const port of [proxyPort, proxyPort + 1, proxyPort + 2]) {
  for (const host of ["localhost", "127.0.0.1"]) {
    origins.push({ Domain: `http://${host}:${port}`, IsDomainVerified: true })
  }
}

root.KeyValueStores.replaceOne(
  { Key: "blocks-secret-os-net-react" },
  {
    Key: "blocks-secret-os-net-react",
    Value: {
      FrontendRuntime: {
        BLOCKS_API_BASE_URL: `http://localhost:${proxyPort}`,
        BLOCKS_IAM_BASE_URL: "https://iam.replicas.test",
        BLOCKS_OS_CLIENT_ID: "replicas-client",
      },
      IamDomain: "https://iam.replicas.test",
      ChatGptEncryptedSecret: "test-encrypted-secret",
      ChatGptEncryptionKey: "test-encryption-key",
      NotificationServiceUrl: `http://proxy:8080/api/logic/Notifier/SendSecretNotification`,
      PeriodicPingConfiguration: { Enabled: "false" },
    },
  },
  { upsert: true },
)

root.Tenants.replaceOne(
  { _id: tenantId },
  {
    _id: tenantId,
    TenantId: tenantId,
    Name: "replicas",
    DBName: rootDb,
    DbConnectionString: "mongodb://mongo:27017",
    IsDisabled: false,
    IsRootTenant: false,
    Applications: origins,
    JwtTokenParameters: {
      Issuer: "https://iam.replicas.test",
      Audiences: ["https://replicas.test"],
      PublicCertificatePath: "https://iam.replicas.test/certificates/replicas.pfx",
      PublicCertificatePassword: "replicas-test",
      PrivateCertificatePassword: "replicas-test",
      IssueDate: new Date(Date.now() - 86400000),
    },
  },
  { upsert: true },
)

print(`seeded ${rootDb}: secret document and tenant ${tenantId} (${origins.length} origins)`)
