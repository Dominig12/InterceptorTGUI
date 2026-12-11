# Automatic releases and in-place updates

The public GitHub Releases page contains stable and previous preview builds for Windows x64. These are self-contained distributions, not cross-platform binaries. The same version is published to NuGet.org for the three .NET 10 SDK packages. Release assets include the ZIP, SHA-256 checksum, and individual packages. The ZIP also bundles the SDK packages and recorder. No SDK or elevated permissions are required to run the Windows distribution.

## Install / update

Extract the ZIP into a dedicated writable directory (not a drive root or junction). Configure once with tools/setup.ps1. Settings and DPAPI-protected keys are stored in data inside the distribution (app/data for bootstrap installations).

Stop the service, close the tray via Exit and close any recorder. From the installed directory:

```powershell
.\update.ps1 -CheckOnly
.\update.ps1
.\tools\start.ps1
```

The updater uses the public GitHub Releases API, includes preview versions, and selects the highest supported version among the latest 100 releases containing both matching assets. It will not downgrade. It downloads into a temporary sibling directory, checks SHA-256 and every file in the release manifest, refuses unsafe paths and reparse points, then replaces distribution-owned files and removes unchanged obsolete managed files. Customized appsettings.json and other local files are preserved. Files colliding with new managed paths cause the update to stop. Modified obsolete managed files are retained; a clean extraction is recommended if stale customized binaries remain.

The checksum detects corruption, not authenticity independent of GitHub. Releases are unsigned. The updater does not start the host automatically or forcibly terminate processes. A backup of changed files is retained beside the installation; automatic rollback is attempted on write failures. This is a per-file transaction with a backup journal, not an atomic directory switch or crash-proof installer. If interrupted, use the backup path printed by the updater or inspect the sibling backup directory. To restore:

```powershell
.\update.ps1 -RollbackFrom "C:\path\to\installation.backup-..."
```

Keep backups until the new version is verified. Manual rollback creates a reverse backup as well. If the running service cannot be stopped, do not update. To refresh existing TGUI windows after a successful restart, reopen them; existing cache pages may still use the old session key.

## Older installations

Old CI ZIPs did not contain update.ps1 or a manifest. The safest migration is to extract the first published release into a new directory, stop the old service, and run tools/start.ps1 there without rerunning setup. LocalAppData configuration and keys are shared. Alternatively copy update.ps1 from a verified release into the old installation root and run it once with -MigrateLegacy. This explicitly permits replacing matching package files; unmatched legacy files remain unmanaged. Check the printed backup path.

## Offline updates

Download the ZIP and its matching .sha256 file from the same GitHub Release. Run:

```powershell
.\update.ps1 -ArchivePath "C:\Downloads\InterceptorTGUI-1.0.0-win-x64.zip" -ChecksumPath "C:\Downloads\InterceptorTGUI-1.0.0-win-x64.zip.sha256"
```

The release must be newer than the installed version. For a legacy installation add -MigrateLegacy.

## Migrating from preview to stable

Older preview updaters only accept preview version strings. For the first stable upgrade, extract the new verified ZIP to a clean directory, or replace the old installation's update.ps1 with the script from that verified ZIP before running the updater. The new script supports both preview and stable versions. Preserve the existing LocalAppData settings and keys.

## Quick installation

For new installations, use the PowerShell bootstrap command in the [README](../README.md#quick-installation-windows-x64-no-net-sdk). It deploys to an empty current directory, puts distribution files in app and creates local launchers and a private plaintext keys.txt in the root. The app/data directory stores settings and DPAPI keys. Local files are not tracked by the release manifest and are preserved by updates. For old flat installations, keep the old directory as a backup, install into a new empty directory, and optionally pass -ImportLegacyKeys to the bootstrap to copy encrypted keys from the old LocalAppData store. The old store is not deleted. Refresh credentials with Export-Keys.cmd after changing account settings. Close the host and tray before updating.

## Release pipeline

Every push to master triggers the existing publish-sdk.yml (same NuGet Trusted Publishing identity). All test jobs must succeed before publishing to NuGet.org and then GitHub Releases. The stable version is major.minor.(run_number - first_run). The 1.0 series starts at run 13 with 1.0.0. For a new major/minor series, update .github/release-version-prefix.txt and .github/release-first-run.txt together; do not lower the resulting version. Manual workflow dispatch creates another version. A rerun of the same workflow keeps its version and skips already published NuGet versions. NuGet and GitHub cannot commit releases atomically together. If NuGet succeeds but GitHub creation fails because of external permissions, fix permissions and rerun the failed release job. A code fix requires a new run. GitHub Packages is not an automatic release target.

### GitHub Release permission errors

The release job requests contents: write and normally uses GITHUB_TOKEN. GitHub may deny creating a tag/release targeting a commit that changes workflow files unless the credential also has Workflows write permission. If the job reports HTTP 403, create a fine-grained personal access token limited to Dominig12/InterceptorTGUI, with Contents and Workflows read/write (Metadata read is automatic). Store it in repository Actions secrets as RELEASE_TOKEN. The release job uses that token if configured; the NuGet OIDC job is unchanged. Do not send tokens in chat or commit them. Repository/organization policies can still restrict PATs or release creation; inspect settings if 403 persists. Existing published GitHub releases are not overwritten. Incomplete drafts require manual inspection.

To recover an older run whose NuGet push succeeded but GitHub release failed, use the Windows and NuGet artifacts from that original run to create the GitHub release manually with its exact version and source commit. Do not rebuild a different commit under an existing version or push the NuGet packages again.
