# Hotfix log

Hotfixes made in the five source repos after the cut-off are ported here by hand and logged below (source repo, commit, what, where it landed).

| date | source repo | commit | change | landed in |
|---|---|---|---|---|
| 2026-11-22 | blocks-data | none (patch `blocks-data-configuration.patch` on the cut-off `cc09fab2`) | Data Gateway Configure opens a configuration page in Data instead of a Blocks OS tab; Storage gets Add and per-card Edit; credentials masked while typed; an empty SFTP port is rejected instead of saved as 0. Ported onto the console's own OS components rather than copied: `/data-gateway/configuration` renders `cross-modules/data-gateway` `DataGatewayContents`, Storage uses `cross-modules/storage` `SaveStorageConfiguration`; the OS `secret-management/data-gateway` and `/storage` pages redirect there and left the OS menus | `client/app/modules/data` (pages/data-gateway-configuration, page-bar/data-gateway-utilities, storage-contents, storage-card), `client/app/cross-modules/storage/pages/storage-configuration/save-storage-configuration`, `client/app/router.tsx`, nav menus |
