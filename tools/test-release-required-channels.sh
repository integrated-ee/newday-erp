#!/usr/bin/env bash
# Checks what infra/live/release.sh does when the live environment requires e-invoice channels (#819), without Azure: the
# whole script runs with fake az, curl and sleep commands first on PATH. The setting EInvoicing__RequiredChannels is on the
# migration job and the server, where a deployment put it; the release changes images only. An image without a required
# channel is refused by its own `migrate` before it opens the database (NewDay.Server; not played here beyond its message),
# and the script has to stop there and show that message, although Azure shows a job's log only while the job runs.
# What a hoster writes in infra/.env and what deploy.sh makes of it is in tools/test-live-own-server.sh.
#
# Run from a clone: bash tools/test-release-required-channels.sh        (needs bash 4.4, git, awk and sed)
set -euo pipefail
cd "$(git rev-parse --show-toplevel)"

tmp=$(mktemp -d)
trap 'rm -rf "$tmp"' EXIT
failures=0
old=registry.test/server@sha256:0001 old_web=registry.test/web@sha256:0001
new=registry.test/server@sha256:0819 new_web=registry.test/web@sha256:0819
refusal="Unhandled exception. System.InvalidOperationException: The setting EInvoicing:RequiredChannels requires e-invoice channels that no module of this build connects: 'ee-operator'. Use the build that contains the module, or correct the setting."

mkdir -p "$tmp/tree" "$tmp/bin"
cp -R infra "$tmp/tree/"
rm -f "$tmp/tree/infra/.env"

# The script knows the refusal by its words, so they must be the product's.
if ! grep -qF 'The setting {Key} requires e-invoice channels that no module of this build connects' src/NewDay.Modules.EInvoicing/EInvoiceRequiredChannels.cs \
    || ! grep -qF 'Key = "EInvoicing:RequiredChannels"' src/NewDay.Modules.EInvoicing/EInvoiceRequiredChannels.cs; then
  echo "FAIL the words of the refusal have changed in EInvoiceRequiredChannels.cs: change release.sh and this check too"; failures=1
fi

cat > "$tmp/bin/az" <<'AZ'
#!/usr/bin/env bash
# The az of tools/test-release-required-channels.sh: never reaches Azure. State in the current folder: calls, revisions
# (name, active, replicas, image), required (the migration job's setting), migrate-fails, live-log (what the job's log
# shows while it runs), stored-log and stored-after (what Log Analytics has, and after how many looks), run.
set -eu
all=" $* " name="" query="" image="" settings=""
echo "az $*" >> calls
while [ $# -gt 0 ]; do
  case "$1" in -n) name=$2 ;; --query) query=$2 ;; --image) image=$2 ;; --set-env-vars) settings=$2 ;; esac
  shift
done
say() { echo "= $*" >> calls; }
newest() { tail -n 1 revisions | cut -f "$1"; }
case "$all" in
  " extension show "*) ;;
  " postgres flexible-server show "*) echo Ready ;;
  " containerapp job show -n migrate "*) if [ -f required ]; then printf '%s\r\n' "$(cat required)"; fi ;;
  " containerapp job show -n dbinit "*) echo pg-test.postgres.database.azure.com ;;
  " containerapp job show "*) ;;
  " containerapp job update "*) echo "${settings#CheckNewProjections__Run=}" > run ;;
  " containerapp job start "*) say "start $name"; echo "$name-abc" ;;
  " containerapp job execution show -n migrate "*)
    if [ ! -f migrate-fails ]; then echo Succeeded; elif [ ! -f looked ]; then touch looked; echo Running; else echo Failed; fi ;;
  " containerapp job execution show "*) echo Succeeded ;;
  " containerapp job logs show -n migrate "*) if [ -f live-log ]; then cat live-log; else echo "ERROR: No replicas found for execution" >&2; exit 1; fi ;;
  " containerapp job logs show "*) echo "newday-check-new-projections run=$(cat run) exit=0 count=0 names= end" ;;
  " containerapp env show -n cae-newdayerp-live "*) echo workspace-id ;;
  " monitor log-analytics query "*)
    case "$all" in *"--workspace workspace-id "*"startswith 'migrate-abc'"*) ;; *) exit 2 ;; esac
    if [ ! -f stored-log ]; then echo "ERROR: the extension is missing" >&2; exit 1; fi
    say "log analytics"
    if [ "$(grep -c '^= log analytics' calls)" -gt "$(cat stored-after 2>/dev/null || echo 0)" ]; then cat stored-log; fi ;;
  " containerapp revision list "*) cat revisions ;;
  " containerapp revision set-mode "*) ;;
  " containerapp revision deactivate "*) say "stop"; sed -i 's/True\t1/False\t0/' revisions ;;
  " containerapp replica list "*) ;;
  " containerapp revision restart "*|" containerapp revision activate "*) say "restart $name" ;;
  " containerapp update -n web "*) say "update web $image"; echo "$image" > web ;;
  " containerapp update -n server "*)
    say "update server $image"; sed -i 's/True\t1/False\t0/' revisions; printf 'server--2\tTrue\t1\t%s\n' "$image" >> revisions ;;
  " containerapp show -n web "*) r="web--$(grep -c '^= update web' calls || true)"
    case "$query" in *"join("*) echo "$r $r $(cat web)" ;; *image*) cat web ;; *) echo "$r" ;; esac ;;
  " containerapp show -n server "*)
    case "$query" in
      *runningStatus*) echo Running ;; *activeRevisionsMode*) echo Single ;;
      *"join("*) echo "$(newest 1) $(newest 1) $(newest 4)" ;; *image*) newest 4 ;; *) newest 1 ;;
    esac ;;
  *) echo "The fake az does not know: az$all" >&2; exit 2 ;;
esac
AZ
printf '#!/usr/bin/env bash\nprintf 200\n' > "$tmp/bin/curl"
printf '#!/usr/bin/env bash\nexit 0\n' > "$tmp/bin/sleep"
chmod +x "$tmp/bin/"*
# The fakes must be what runs. If not, for whatever reason, stop here; and a real az would find nobody signed in.
export AZURE_CONFIG_DIR="$tmp/no-azure-profile"
for fake in az curl sleep; do
  if [ "$(PATH="$tmp/bin:$PATH" command -v "$fake")" != "$tmp/bin/$fake" ]; then echo "The fake $fake is not the one that would run. Nothing was run." >&2; exit 2; fi
done

n=0
case_() {  # <what> : a live server on its first revision, which requires ee-operator, and an image whose migration fails
  n=$((n + 1)); what=$1; ok=true
  mkdir "$tmp/$n"; cd "$tmp/$n"
  printf 'server--1\tTrue\t1\t%s\n' "$old" > revisions
  echo "$old_web" > web; echo ee-operator > required; touch migrate-fails
}
release() {
  code=0; out="$PWD/out"; : > calls; rm -f looked
  AZURE_SUBSCRIPTION_ID=00000000-0000-0000-0000-000000000819 PATH="$tmp/bin:$PATH" \
    "$BASH" "$tmp/tree/infra/live/release.sh" "$@" > "$out" 2>&1 < /dev/null || code=$?
}
expect() {
  local that=$1; shift
  if "$@"; then return; fi
  echo "FAIL $what: $that"
  if $ok; then echo "    exit code $code; what happened:"; sed 's/^/      /' calls; echo "    output:"; sed 's/^/      /' "$out"; fi
  ok=false; failures=$((failures + 1))
}
done_() { if $ok; then echo "ok   $what"; fi; }
succeeds() { [ "$code" -eq 0 ]; }
fails() { [ "$code" -ne 0 ]; }
says() { grep -qF -- "$1" "$out"; }
silent() { ! says "$1"; }
steps() { [ "$(grep '^= ' calls | grep -v '^= log analytics' | sed 's/^= //' | tr '\n' ';')" = "$1" ]; }
untouched="No server was stopped or started, and the database is as it was."

case_ "an image without the channel: refused by the migration job, and the message comes from Log Analytics"
echo "$refusal" > stored-log; echo 2 > stored-after
release "$new" "$new_web"
expect "the release fails" fails
expect "nothing after the migration job: no rights, no question, no app" steps "start migrate;"
expect "the migration's own message is shown" says "$refusal"
expect "it says first what to look at, before the wait" says "requires the e-invoice channels ee-operator"
expect "it names the image" says "refused $new before it opened the database"
expect "it says that nothing changed" says "$untouched"
expect "a corrected setting needs a deployment" says "correct NEWDAY_REQUIRED_CHANNELS and run deploy.sh"
expect "no way back: the old server goes on" silent "Go back:"
expect "and not that the database may be migrated" silent "may be migrated already"
done_

case_ "  ... the message was seen while the job ran: no wait for Log Analytics"
echo "$refusal" > live-log
release "$new" "$new_web"
expect "the release fails" fails
expect "the message is shown" says "$refusal"
expect "once" test "$(grep -cF "$refusal" "$out")" -eq 1
expect "nothing else was asked" test "$(grep -c 'log-analytics' calls)" -eq 0
expect "it says that nothing changed" says "$untouched"
done_

case_ "  ... and no log can be read: it still says what the environment requires, and claims nothing"
release "$new" "$new_web"
expect "the release fails" fails
expect "nothing after the migration job" steps "start migrate;"
expect "the channels" says "requires the e-invoice channels ee-operator"
expect "the image" says "whether this is the right image: $new"
expect "where the log is" says "Its whole log could not be read."
expect "it does not claim that the database is as it was" silent "$untouched"
done_

case_ "Log Analytics never has it: the wait ends"
: > stored-log
release "$new" "$new_web"
expect "the release fails" fails
expect "after twenty looks" test "$(grep -c '^= log analytics' calls)" -eq 20
expect "it says so" says "Its whole log could not be read."
done_

case_ "a migration that fails for another reason is not called a refusal"
echo "Unhandled exception. Npgsql.PostgresException: 42P07" > live-log
release "$new" "$new_web"
expect "the release fails" fails
expect "its log is shown" says "42P07"
expect "the database may be migrated" says "may be migrated already"
expect "no word of channels" silent "channels"
done_

case_ "an environment that requires nothing: a failure without a log says nothing of channels"
rm required
release "$new" "$new_web"
expect "the release fails" fails
expect "no word of channels" silent "channels"
done_

case_ "the first deployment's migration (--database-only) is refused the same way"
echo "$refusal" > stored-log
release --database-only "$new"
expect "it fails" fails
expect "the message is shown" says "$refusal"
expect "the key database's rights are not given" steps "start migrate;"
done_

case_ "--stop-old-server with such an image: the server is stopped, so the way back comes first"
echo "$refusal" > stored-log; echo "2026-12-31T10:00:00Z Database not reachable yet; retrying." > live-log
release --stop-old-server "$new" "$new_web"
expect "it fails" fails
expect "no new server" steps "stop;start migrate;"
expect "the message is shown" says "$refusal"
expect "the way back, with the images that ran" says "Go back:  bash infra/live/release.sh --stop-old-server $old $old_web"
expect "it does not say that no server was stopped" silent "$untouched"
wait_line="$(grep -nF "Waiting for the job's log" "$out" | cut -d: -f1)"
expect "the way back is there before the wait for the log too" test "$(grep -nF "Go back:" "$out" | head -n 1 | cut -d: -f1)" -lt "$wait_line"
expect "and what could be read of the log" test "$(grep -nF "Database not reachable yet" "$out" | head -n 1 | cut -d: -f1)" -lt "$wait_line"
done_

case_ "an image with the channel: released, and the setting stays, because only images are changed"
rm migrate-fails
release "$new" "$new_web"
expect "it succeeds" succeeds
expect "the usual steps" steps "start migrate;start dbinit;start check-new-projections;update server $new;update web $new_web;start check-new-projections;"
expect "no setting of the migration job or an app is written" test -z "$(grep -E 'env-vars|--yaml|--secrets' calls | grep -v 'job update -n check-new-projections')"
expect "nor any taken away or replaced" test -z "$(grep -E 'remove-env-vars|replace-env-vars|remove-all' calls)"
done_

if [ "$failures" -eq 0 ]; then echo "test-release-required-channels: all passed"; else echo "test-release-required-channels: $failures failed"; exit 1; fi
