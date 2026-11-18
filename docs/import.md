# Import record

The five source repos were copied (tracked files of `dev`) into `import/<repo>/` by a one-off script, `tools/import.sh`
(removed once the import was done; it is in git history before the clean-up).
Later hotfixes are hand-ported and logged in `docs/hotfix-log.md`.

`import/` was deleted in Task 26, once everything in it had moved or was accounted for in `docs/test-exclusions.md`.
The comments that cite `import/<repo>/...` name the cut-off source; read it from git:
`git archive 001db596 import/<repo> | tar -x -C <dir>` (commit `001db596`, "import five repos at cut-off").

| repo | sha | date | who |
|---|---|---|---|
| blocks-os | 2405f4c1937b66d4a1f96fb0b535409179fe7210 | 2026-11-16 | lakitur.rahman@selisegroup.com |
| blocks-data | cc09fab2764ff1cd733397b109c3ae7d4f1dc6f6 | 2026-11-16 | lakitur.rahman@selisegroup.com |
| blocks-logic | cc53d9383b0b22305a28b43682108d302b7cdde2 | 2026-11-16 | lakitur.rahman@selisegroup.com |
| blocks-localization | 4e776e76315901fd3b03511d31324fb755fcf1ff | 2026-11-16 | lakitur.rahman@selisegroup.com |
| blocks-monitor | a01fd4f6352cdc36d8a2c82563cbcbd522d03714 | 2026-11-16 | lakitur.rahman@selisegroup.com |
