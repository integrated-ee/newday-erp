# New Day development on macOS

Setting up a development machine on macOS (Apple Silicon). The guide was first written for moving development from
a Windows laptop to a MacBook Pro (#413), so sections 4 to 6 also say what to bring over from another machine.

## 1. Tools

```bash
# Homebrew first: https://brew.sh
brew install --cask dotnet-sdk docker        # .NET 10 SDK, Docker Desktop
brew install node git gh python               # Node >= 22.15 (web/package.json engines), GitHub CLI
dotnet --version                              # 10.x
node --version                                # >= 22.15
```

- Start Docker Desktop once. Settings → Resources: at least 8 GB memory and 4 CPUs. Local CI and Testcontainers start
  many PostgreSQL containers; less memory makes tests flaky (#395, #394).
- If a shell profile sets `DOTNET_ROOT` or `DOTNET_ROOT_ARM64` to another .NET (for example Homebrew's `dotnet@8` for
  other tools), test executables cannot start and `dotnet test` says only "No test is available". `tools/local-ci.sh`
  points them at the SDK on PATH; for your own runs use
  `DOTNET_ROOT_ARM64=$(brew --prefix dotnet)/libexec dotnet test ...`.
- The images we use (`postgres:17`, `gotenberg/gotenberg`) are multi-arch, so Apple Silicon runs them natively.

## 2. Repository

```bash
gh auth login                                 # your GitHub account
mkdir -p ~/projects && cd ~/projects
gh repo clone integrated-ee/newday-erp
cd newday-erp
dotnet build NewDay.slnx -c Release -warnaserror
cd web && npm ci && npx playwright install && cd ..
```

Worktrees for agent work go next to the checkout: `~/projects/newday-erp-wt/<issue>`.

## 3. Run the local stack

```bash
cd ~/projects/newday-erp
dotnet run --project src/NewDay.AppHost      # Aspire: web http://localhost:5173, sign-in :5180, dashboard :15180
```

Check the ports are free first: `lsof -i :5173 -i :5180 -i :15180 -i :19180 -i :20180`. Sign in at
http://localhost:5173 with the development users (Dev Admin = `admin@dev`). The stack keeps its database in the
Docker volume `newday-postgres-data` and its files in `src/NewDay.Server/.data/blobs`
(`docs/runbooks/local-backup.md`).

## 4. Bring local data over from another machine

Skip this unless another machine has local data you want to keep: a fresh stack has the development users and the
demo company of the dev seed.

If the stack on another machine holds data you want to keep, back it up there with `tools/backup-local.sh`
(`docs/runbooks/local-backup.md`) and copy the backup folder to `~/newday-backups/` on the Mac. A backup holds a
company's books and personal data: copy it privately (an external disk or a private cloud folder), never into the
repository.

On the Mac, with the backup folder copied to `~/newday-backups/<backup>`:

```bash
cd ~/projects/newday-erp
tools/restore-local.sh ~/newday-backups/<backup>    # drill first: must pass on the Mac too
```

The backup and restore scripts use GNU options of `tar`, `date` and `head` and have not been checked with the
tools macOS ships (#677).

Then restore for real as `docs/runbooks/local-backup.md` "Restore for real" says: stop the stack, recreate the
volume (this deletes the demo data the first start created), restore `globals.sql`, `data/newday.dump`,
`keys/newday_keys.dump` and `blobs.tar.gz`, start the stack again and compare the trial balance with the backup's
`counts-newday.txt`.

## 5. Other files outside the repository

Scripts, exports or other working files kept next to the checkout on the other machine are in no repository. Where
they hold accounting or personal data, copy them privately, as the backup, and never put them in a public
repository.

## 6. Claude Code

1. Install Claude Code (CLI: `npm install -g @anthropic-ai/claude-code`, or the Claude desktop app) and sign in.
2. Open `~/projects/newday-erp`. The repository brings `CLAUDE.md`, `.claude/agents/` (test-author, implementer,
   code-reviewer, architect, grunt) and `tools/` (local CI, merge gate), so the process comes with the checkout.
3. **Personal settings are per machine** (optional). If you keep your own, recreate them on the Mac:
   - `~/.claude/CLAUDE.md`: one written for another system names that system's shell and tools. An example for
     macOS is below.
   - `~/.claude/settings.json`: a hook that blocks commits on `main` is worth having. It is a PreToolUse hook on
     Bash that refuses a commit while the current branch is `main`; set it up with `/hooks`.
4. **Memory is per machine.** Copy the memory folder so the Mac session starts with what earlier sessions
   recorded (the project map and the lessons learned):
   - Windows: `C:\Users\<you>\.claude\projects\C--Users-<you>-projects-ai-erp\memory\`
   - Mac: `~/.claude/projects/-Users-<you>-projects-ai-erp/memory/` (the folder name is the checkout path with `/`
     replaced by `-`; open Claude Code in the checkout once and it creates the project folder).
5. A session's conversation stays on the machine it ran on. Through Remote Control you can still read it from
   the Mac (claude.ai/code) while that machine is on; new work starts in a Mac session.

### An example `~/.claude/CLAUDE.md` for macOS

```markdown
# Global Project Rules
## Git Workflow
- Always create a feature branch before making changes. Never commit directly to main/test branches.
- Use conventional commit messages. Verify the branch before committing.
## Task Execution
- Execute directly; plan only when asked. Give direct answers.
## Commit & Push
- Run tests when the project has them. NEVER push without explicit approval, unless the project's own CLAUDE.md
  gives standing authority.
## Code Review
- Always use the `code-reviewer` subagent for reviews.
## Environment
- macOS (Apple Silicon), zsh, Homebrew. Docker Desktop for containers.
- Check a port before starting a server: `lsof -i :<port>`.
## Destructive Operations
- Never run `docker rm`/`docker stop`, force-push or reset --hard without explicit confirmation.
```

## 7. Local CI and the merge gate on the Mac

`tools/local-ci.sh <sha>` and `tools/merge-when-green.sh <pr>` are bash scripts and run on macOS as they are (the
Windows-only bits — `cygpath`, `MSYS_NO_PATHCONV` — are guarded). They post the `local-ci` status from whichever
machine ran them, so the gate works from any machine with write access to the repository; without it, run local CI
with `--no-status`. If something in local CI turns out to be Windows-only, fix it in a `fix/` PR.

Local CI logs every stage with its duration and ends with a timing line (`local-ci: timing ...`). It runs one run at
a time unless the machine has at least 32 GB of memory and Docker at least 12 GB; a MacBook Pro with 24 GB (Docker
7.7 GB) runs one. To try two anyway: `NEWDAY_CI_SLOTS=2 tools/local-ci.sh <sha>` (watch for the flaky tests of #394).
Within a run it tests one project per 8 GB of memory at a time, so 3 on that MacBook; `NEWDAY_CI_TEST_PROJECTS`
overrides it.

PRs merge on fast CI: `tools/local-ci.sh --fast <sha>` (status `local-ci-fast`, about 5 minutes); the full run goes on
main once per batch with `tools/main-ci.sh` (`docs/process.md`, "Fast CI on PRs, full CI on main").

To bring a branch up to date with main, use `tools/merge-main.sh <worktree> [--push]`: it resolves conflicts in the
generated contract files by regenerating them (`docs/process.md`, "Keeping branches up to date").

## 8. Checklist

- [ ] `dotnet build NewDay.slnx -c Release -warnaserror` passes
- [ ] `dotnet test tests/NewDay.Kernel.Tests` passes (Docker not needed) and one Testcontainers project passes
- [ ] `web`: `npm test` and `npm run test:e2e` pass
- [ ] the stack runs; sign-in works
- [ ] if data was brought over: backup restored; trial balance equals the backup's counts
- [ ] Claude Code signed in; personal settings and memory in place, if you use them
- [ ] `tools/local-ci.sh` passes once on `main` (with `--no-status` if you have no write access)
