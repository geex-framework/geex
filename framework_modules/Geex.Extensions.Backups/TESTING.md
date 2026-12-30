# Backups verification

Run from the Geex repository root in PowerShell 7. Backend prerequisites are .NET 10 and `redis-server` 6 or later with ACL support, `mongod`, `mongodump`, `mongorestore` on PATH (or `GEEX_BACKUP_MONGOD`, `GEEX_BACKUP_MONGODUMP`, `GEEX_BACKUP_MONGORESTORE`). Frontend prerequisites are the workspace's Node/pnpm versions and installed workspace dependencies. No application database configuration is read by the fixture.

```powershell
pwsh ./scripts/testing/test-backups.ps1
```

Use `-Scope Backend` or `-Scope Frontend` for focused work. Every test stage follows a successful build. Schematics is JavaScript with no build stage. A failed build stops dependent tests. Evidence is centralized in ignored `.test-evidence/database-backup/<run-id>`: build/test logs, `results.trx`, and a local NuGet package. Page compiler output is in `.test-evidence/database-backup/page`. The script never publishes packages.

For an externally managed test MongoDB, set `GEEX_BACKUP_TEST_MONGO_URI`. The fixture replaces its database name with a fresh `geex_backup_test_*` name and cleans only databases it allocates. Otherwise it starts a local `mongod`. The server must support the test failpoints. `GEEX_BACKUP_TEST_EVIDENCE` selects the evidence directory; cleanup preserves its `cases` observations. Consuming applications validate their own environment and map these variables in their test runner.

The fixture normally starts its own Redis. To supply an empty, disposable Redis on `127.0.0.1`, set both `GEEX_BACKUP_TEST_REDIS_PORT` and `GEEX_BACKUP_TEST_REDIS_RUN_ID` from the new instance (use the `run_id` field in `INFO server`). Reserve the whole server for this suite because the cancellation test temporarily denies the default user `PUBLISH` across all databases. Enable logical databases 0 through 2.

- The cancellation publication failure test uses DB 0 and observes the lock through a separate connection.
- The regular backup tests use DB 1.
- The three cross-process backup workers share DB 2 across MongoDB databases. The parent checks the lock in DB 2 before startup and after exit. If a worker is killed, its lock stays isolated from the other tests.

Dispose of the supplied instance after the run. The cross-process subscription test launches its own local `redis-server`.

Cancellation tests locate the specific archive in the running `mongodump` command line using WMI on Windows and `/proc` on Linux. The test account needs permission to inspect its own child processes.

## Automated coverage

| Area | Expected evidence |
| --- | --- |
| Archive integrity | Real isolated MongoDB export/restore preserves BSON values and indexes and excludes another database. |
| Entity lifecycle | Repeated saves/deserialization do not start another export; callbacks are awaited in order; failed final persistence is compensated. A standalone MongoDB failpoint interrupts the Blob update after staging. An independent read checks that the backup never reached `Succeeded`, then verifies the failure and removal of the reserved association. |
| Execution lock | Ordinary Redis claims acquire one String key across processes/databases. Force replaces the current token and attempts cancellation. Publication failure and unresponsive old executions do not prevent new work. After the latest execution releases, ordinary work can continue; older completion cannot delete the new lock. Manual/forced work does not consume scheduled slots; timeout/shutdown cancel work. |
| Automatic switches | Turning off `BackupsModuleOptions.Enabled` removes execution services and scheduling. While the module is enabled, manual backups run with automatic backups on or off, including when the background module or its Cron scheduling is disabled. `backupsEnabled` reports whether `BackupsJob` is registered. |
| Retention | A manual run leaves excess automatic backups untouched. A scheduled run retains seven newest successful automatic archives. Older manual backups, records with the source field absent, their BlobObjects/files, and unrelated files survive. Explicit expiration still removes protected archives. |
| Synchronous cleanup | Deletion and final state persistence complete before success. A failed save leaves the physical file intact. After a post-commit filesystem failure, retry uses the persisted key and protects any new reference to the same content. Partial deletion permits explicit retry; failures retain Succeeded with a cleanup error. A real isolated MongoDB failpoint checks failure of the final state update after file/Blob removal. Later backups do not resume failed cleanup. Healthy automatic retention excludes these failures and continues other candidates, while database errors abort retention. Native cancellation leaves unstarted cleanup untouched. Each execution attempts to release its token after cleanup and child-process exit. |
| Manual notifications | Both the message and its delivery should retain the original tenant on success, cancellation, failure and recovery. Retrying should preserve the read state. |
| Submission tracking | The returned ID is queryable immediately. Failed historical cleanup does not prevent a new archive. Ordinary work is rejected while the current lock is held. |
| Archive cleanup | Only the BlobObject referenced by the backup is deleted. Unbound archives remain for manual handling. Unrelated same-name files and shared content survive cleanup. Unconfirmed Running records and their files remain untouched. |
| Download responses | Real loopback HTTP checks preserve ordinary/archive bytes and headers, return errors before attachment transmission, abort partial/short streams, and dispose cancelled streams. |
| Diagnostics | A real authentication failure persists the tool exit code and sanitized diagnostic; URI/credential redaction and summary length are checked. |
| GraphQL contract | The backups query/mutation fields expose Boolean results, nullable tracking IDs and source, apply Backups permissions, preserve enum values, and validate the frontend package's actual operation documents. |
| Frontend API | A real Apollo client with host `errorPolicy: ignore` still rejects GraphQL errors. Partial responses throw; explicit false/null remains a business rejection. |
| Page | Strict Angular compilation checks the template. Controller tests cover permissions, manual submission with automatic backups disabled, mixed-list submission resets, stale-data failures, cleanup retries, rejection vs failure, and out-of-order refreshes. UI services are mocked; these are not browser end-to-end tests. |
| Schematics | Add/sync generates backup files and preserves locally modified files under the existing conflict rules. |
| Packaging | A local NuGet package is produced; release and prerelease workflow packing lists both include Backups. |

The release workflow runs the backend schema/options/diagnostics tests after building, and builds/tests the frontend page before npm publication. Full backend integration tests require MongoDB tools and run through the script; they are not silently substituted with the smaller release check.

Additional regression coverage includes Redis communication between independent processes, notification type reconstruction, namespace isolation, cache connection reuse, manual-result message idempotence/read preservation, UTC result timestamps and repair of uninitialized timestamps, notification failures, same-route/cached-page actions and subscription lifecycle cleanup.

The consuming PIMS repository also provides `scripts/testing/run-backups-e2e.ps1`. It builds both hosts and the frontend, creates isolated loopback MongoDB/Redis and archive storage, and runs the real page through login, backup, WebSocket reconciliation, result-message navigation, download integrity/restore and synchronous cleanup. Separate scenarios exercise automatic retention, export failures and standalone management APIs. Its dedicated Playwright configuration requires a generated isolated fixture, uses one worker/zero retries, and retains per-run reports, traces, screenshots, failure videos and archive verification evidence. See PIMS `server/BACKUPS.md` for prerequisites and invocation; these browser tests complement the module/controller tests above.

## Host acceptance checks

Use an isolated host with matching backend, frontend package and page template versions. These checks create/delete test archives, so do not point them at production as part of routine automated verification.

1. With automatic execution disabled, history remains queryable and manual start still works. Repeat with the background-job global switch disabled. Verify start/expire controls separately with query-only permissions.
2. Apply a filter that excludes new backups and navigate past page 1. Submit a backup. The page should clear its filters, return to page one and show both manual and automatic records. Manual completion messages received through `onPrivateNotify` silently refresh the list without polling or resetting filters/page. Verify success/failure/cancellation and reconnect readiness; unrelated messages must not refresh it. No refresh timestamp or manual refresh button is shown.
3. Attempt a second ordinary submission while the current lock is held. It should report a rejected/busy operation. A GraphQL exception should instead report failure. Force backup shows its own confirmation, sends force=true and attempts to cancel the current execution before proceeding, allowing overlap if cancellation fails. Once the latest backup releases its lock, ordinary work may start even if an older execution remains alive. Verify a query-only user cannot force a backup.
4. Download a successful archive and verify it in an isolated restore target as described in README.md.
5. Interrupt cleanup after deletion starts. The row retains Succeeded with a cleanup error and no enabled download. A new backup must not resume it. Explicitly retry cleanup; the row becomes Expired with no BlobObject reference/error. There is no intermediate cleanup status.
6. Interrupt connectivity during a same-query silent refresh: keep previous rows, show stale-data feedback, and disable destructive actions. A failed changed filter/page instead shows an error empty state with no old total. Restore connectivity and verify normal refresh resumes.
7. Verify manual/automatic/unknown source labels. Run enough automatic backups to exceed retention: only older automatic archives should disappear. Archives with Manual or Unknown source must remain downloadable; explicitly expire them to confirm manual cleanup still works.
