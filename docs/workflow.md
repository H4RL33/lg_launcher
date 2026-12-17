# Development and release workflow

[Developer documentation](README.md) · [Build and test guide](source/build-and-tests.md)

| Branch | Purpose | How changes arrive |
| --- | --- | --- |
| `dev` | Ordinary development and unslated work | Squash a focused topic pull request into `dev`. |
| `next` | Integration testing and opt-in previews for the next release | Open a pull request from a topic based on `next` with only selected `dev` commits. |
| `main` | Stable source and release tags | Merge a versioned release pull request from this repository's `next` using a merge commit. |
| `hotfix/vX.Y.Z` | Emergency maintenance of a shipped Stable version | Branch from the exact Stable tag and apply focused fixes. |

## Develop on dev

1. Fetch `origin` and branch from `origin/dev`. Agents use `codex/<short-topic>` for their working branches. Verify the active branch before editing and keep unrelated working-tree changes intact.
2. Keep commits focused so they can be promoted independently. Include relevant documentation and regression coverage. Use the [build and test guide](source/build-and-tests.md) to choose checks.
3. Open the pull request against `dev`. Mark the release scope **Unslated** by default. Squash to a descriptive commit so each completed change has a clear promotion unit.

## Promote selected work to next

1. Once a maintainer selects a change, cut a topic branch from `origin/next`. Cherry-pick the approved commits from `dev` with `git cherry-pick -x <commit>` in dependency order. Keep the rest of `dev` out of the promotion.
2. Open a pull request against `next`. List the original `dev` commits, dependencies, and checks in the pull request. Windows integration runs desktop and Setup smoke tests.
3. When integration finds a bug in a selected change, fix it on `dev` and promote the fix through the same path. Prepare version and release notes once the release scope is agreed.

## Publish a Next preview

1. Set the Desktop project version on `next` to the intended three-part base version. Include and review `RELEASE-NOTES.md` in a pull request into `next` titled `chore(release): prepare vX.Y.Z-next.N`. Wait for the pull request's Windows integration and release notes checks before merging.
2. With release authorization, push an annotated `vX.Y.Z-next.N` tag pointing to the selected first-parent `next` commit. The tag workflow verifies that exact commit. The lint and core run on the branch push can finish in parallel. Start `N` at 1 for a new base version and choose a higher revision for subsequent previews of that version. The range is 1–32767. For example, the first preview for `0.1.18` uses `v0.1.18-next.1`.
3. Check the publication workflow. It builds and smoke-tests Setup on one runner while another runs lint, core fixtures, and the preview-to-stable Setup upgrade. Both must pass for the same commit before GitHub publishes the prerelease. **Confirm the public release body matches the tagged `RELEASE-NOTES.md`** so users see the reviewed notes in About. [Next preview packaging](source/build-and-tests.md#next-preview-windows-releases)

Rerun the tag workflow after a transient runner failure. When verification requires a source fix, promote the fix with notes for a new preview revision.

## Publish a Hotfix

1. For the first emergency fix, create a maintenance branch from the affected Stable tag, for example `git switch -c hotfix/v0.2.2 v0.2.2`. Start subsequent fixes from that branch tip. Apply and review the critical changes, for example with `git cherry-pick -x <commit>`. Keep the history linear and carry the fix forward through `dev` and `next`.
2. Keep the Desktop project version at the affected Stable version. Update `RELEASE-NOTES.md` with heading `# Loosey Launcher v0.2.2-hotfix.1` and a short Fixed section. Increase the revision for each new build of the same base. Revisions range from 1 to 32767.
3. Push the maintenance branch. With release authorization, tag its tip with `git tag -a v0.2.2-hotfix.1 -m 'Loosey Launcher v0.2.2-hotfix.1'` and push the tag. The tag workflow verifies Setup, lint, core fixtures, and the same-version install before publishing the verified Setup and notes. For a transient runner error, rerun the tag workflow. For a source correction, publish a new revision. [Hotfix packaging](source/build-and-tests.md#hotfix-windows-releases)

GitHub publishes Hotfix builds as prereleases and keeps the Latest Stable download in place. In-app Hotfix support starts with v0.2.2. Users on the Hotfix channel continue to receive newer Stable releases.

## Publish from main

1. Bring `next` up to date with `main`, set the approved three-part version, and commit `RELEASE-NOTES.md` for the stable tag. Open `next` → `main` with the title `chore(release): vX.Y.Z`. Include the tested `next` commit and review the notes in the pull request.
2. Wait for the required **Release integration** check and review the results before creating the merge commit. Follow the [stable release procedure](source/build-and-tests.md#stable-windows-releases) to tag the resulting `main` commit as `vX.Y.Z`. GitHub builds Setup from that commit. Obtain authorization before publishing a release.
3. Merge `main` back into `next` and `dev` after publication so both branches receive the released version and history. Preserve unslated changes on `dev` when resolving overlaps.

The [main branch ruleset](https://github.com/H4RL33/lg_launcher/rules) requires a pull request, a merge commit, and a successful **Release integration** check from GitHub Actions with the current `main`. It blocks force pushes and deletion and applies to administrators. Required approvals are set to zero so the maintainer can merge their own release pull request after CI passes.

## Commit, pull request, and release templates

Use `type(scope): imperative summary` for commit subjects, pull request titles, and merge subjects. Common types are `feat`, `fix`, `docs`, `test`, `refactor`, `perf`, `build`, `ci`, `chore`, and `revert`. Use a concrete scope such as `library`, `artwork`, `updater`, or `release`. Examples include `fix(artwork): keep shared Steam downloads alive` and `test(updater): cover restart timeouts`.

- **Commits** — Add the reason for the change and verification results in the body. For interactive commits, the [commit message template](../.gitmessage) can be enabled with `git config --local commit.template .gitmessage`.
- **Pull requests** — Fill in Summary, Verification, and Release scope from the [pull request template](../.github/pull_request_template.md). Include an issue or originating commit when applicable.
- **Release notes** — Commit `RELEASE-NOTES.md` at the root of the source tree you will tag. Use `# Loosey Launcher vX.Y.Z` for stable or `# Loosey Launcher vX.Y.Z-next.N` for a preview or the matching Hotfix tag for an emergency release. Include at least one short user-facing bullet under `## Added`, `## Changed`, or `## Fixed`. Include upgrade instructions when users need to take action. GitHub publishes this file as the release body that About reads.
