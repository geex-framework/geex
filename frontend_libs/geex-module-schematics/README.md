# @geexcode/geex-module-schematics

Install Geex admin UI modules as **source** under `src/app/modules/<name>`.

```bash
pnpm geex add identity
pnpm geex sync identity
pnpm geex sync --all
```

- Default path: `src/app/modules`
- Refuses overwrite on `add` unless `--force`
- Overlay modules (including `identity`, `blob-storage`, `backups`, `approval-flows`, `favorites`, `mocking`) install/sync from `files/extensions/<name>` only (no blank scaffold merge)
- `sync` skips existing files unless `--force`
- `sync` without a name (or with `--all`) syncs every module in `.geex/modules.json`
- Add only independent workspaces or lists to `menuContribution`. Keep create, edit and detail routes in the module router. Open them from the list or the relevant business action. Apply the same rule to server-provided menus.
- Registers each module once in `module-registry.ts` and records it in `.geex/modules.json`. Keep the route, menu group and locale declarations in the registry. The installer recognizes the system configuration group or a group containing the identity menu spread. A missing anchor in an existing registry produces an error naming the declaration.
- Use the built-in template names `authentication` and `multi-tenant`. For a custom module the manifest records `blank`. An unknown or empty template in a sync entry produces an error before that module is written.
- `sync --force` replaces matching files. Review the application-specific changes before applying it. Run the host's GraphQL generation and build after syncing.
- Updates `templateVersion` / `syncedAt` on `sync`

Favorites contributes translations for the shared favorites components in the personal center and approval flow pages. See the [favorites integration guide](../../framework_modules/Geex.Extensions.Favorites/README.md). The `identity` / `approval-flows` / `favorites` installers add the favorites package dependency; run `pnpm install` after generation.
