#!/usr/bin/env bash
# Checks what a hoster adds to the live server (#819) without Azure: the lines in infra/.env (infra/env.sh), their check
# (infra/live/server-settings.sh), what infra/live/deploy.sh does with them, what the template makes of them, and the
# server image from a hoster's own Dockerfile (infra/live/build-images.sh). The scripts run in copies, with fake az, docker
# and sleep commands first on PATH and with invented values. A fake az that is asked something it does not know fails.
# The template's part compiles it offline with `bicep snapshot`, and is skipped when there is no bicep: on PATH, where
# `az bicep install` puts it, or in $BICEP. The release's part is in tools/test-release-required-channels.sh.
#
# Run from a clone: bash tools/test-live-own-server.sh        (needs bash 4.4, git, awk and sed; python for the template)
set -euo pipefail
cd "$(git rev-parse --show-toplevel)"

tmp="$(cd "$(mktemp -d)" && (pwd -W 2>/dev/null || pwd))"  # as Windows programs and pwd -W write it
bin="$(cd "$tmp" && pwd)/bin"                               # as PATH needs it: the colon of C:/ would split it
trap 'rm -rf "$tmp"' EXIT
failures=0
unset "${!NEWDAY_@}" SERVER_IMAGE WEB_IMAGE BACKUP_FILES 2>/dev/null || true
export AZURE_SUBSCRIPTION_ID=00000000-0000-0000-0000-000000000819 NEWDAY_ALERT_EMAIL=alerts@example.com
export GIT_CONFIG_GLOBAL="$tmp/gitconfig" GIT_CONFIG_NOSYSTEM=1
printf '[user]\n\tname = Test\n\temail = test@example.com\n[commit]\n\tgpgsign = false\n[core]\n\tautocrlf = false\n[protocol "file"]\n\tallow = always\n' > "$GIT_CONFIG_GLOBAL"
public=registry.test/newday-server@sha256:0001 own=registry.test/newday-server@sha256:0819 web=registry.test/newday-web@sha256:0001

mkdir -p "$tmp/bin" "$tmp/tree"
cp -R infra "$tmp/tree/"
rm -f "$tmp/tree/infra/.env"
live="$tmp/tree/infra/live"

case_() { what=$1; ok=true; code=0; out="$tmp/out"; : > "$out"; }
expect() {  # <what> <command...>
  local that=$1; shift
  if "$@"; then return; fi
  echo "FAIL $what: $that"
  if $ok; then echo "    exit code $code; output:"; sed 's/^/      /' "$out"; if [ -f "$tmp/calls" ]; then echo "    calls:"; sed 's/^/      /' "$tmp/calls"; fi; fi
  ok=false; failures=$((failures + 1))
}
done_() { if $ok; then echo "ok   $what"; fi; }
succeeds() { [ "$code" -eq 0 ]; }
fails() { [ "$code" -ne 0 ]; }
says() { grep -qF -- "$1" "$out"; }
silent() { ! says "$1"; }
called() { grep -qF -- "$1" "$tmp/calls"; }
uncalled() { ! called "$1"; }

# ---- infra/.env -------------------------------------------------------------------------------------------------------

env_file() { printf '%s\n' "$@" > "$tmp/tree/infra/.env"; }
read_env() { (unset NEWDAY_ALERT_EMAIL; . "$tmp/tree/infra/env.sh"; for v in "${!NEWDAY_@}"; do printf '%s=[%s]\n' "$v" "${!v}"; done) > "$out" 2>&1 || code=$?; }

case_ "infra/.env: settings and secret names are gathered, taken literally"
env_file 'NEWDAY_REQUIRED_CHANNELS=ee-operator' 'NEWDAY_SERVER_SETTING__Example__Url=https://example.com/?a=1;b=$HOME "x"' \
  $'NEWDAY_SERVER_SETTING__Example__Environment=test\r' 'NEWDAY_SERVER_SECRET__Example__ApiToken=example-api-token' \
  '#NEWDAY_SERVER_SETTING__Example__Off=1' 'NEWDAY_SERVER_OTHER=1'
read_env
expect "it is read" succeeds
expect "the channels" says 'NEWDAY_REQUIRED_CHANNELS=[ee-operator]'
expect "the first setting, as it is written" says 'NEWDAY_SERVER_SETTINGS=[Example__Url=https://example.com/?a=1;b=$HOME "x"'
expect "the second, without the carriage return" grep -qx 'Example__Environment=test' "$out"
expect "the secret's name" says 'NEWDAY_SERVER_SECRETS=[Example__ApiToken=example-api-token'
expect "nothing of a comment" silent Example__Off
expect "another name is ignored and reported" says "ignored the line that sets 'NEWDAY_SERVER_OTHER'"
done_

case_ "infra/.env: a script that another one starts reads it again without doubling the lines"
(. "$tmp/tree/infra/env.sh"; . "$tmp/tree/infra/env.sh"; printf '%s' "$NEWDAY_SERVER_SETTINGS") > "$out" 2>/dev/null
expect "each once" test "$(grep -c 'Example__Environment=test' "$out")" = 1
done_

case_ "infra/.env without these lines sets none of them"
env_file 'NEWDAY_ALERT_EMAIL=alerts@example.com'
read_env
expect "only what it says" test "$(cat "$out")" = 'NEWDAY_ALERT_EMAIL=[alerts@example.com]'
done_
rm "$tmp/tree/infra/.env"

# ---- the check of the lines ---------------------------------------------------------------------------------------------

check() {  # <settings> <secrets> [<channels>]
  (. "$live/server-settings.sh"; NEWDAY_SERVER_SETTINGS=$1 NEWDAY_SERVER_SECRETS=$2 NEWDAY_REQUIRED_CHANNELS=${3:-} check_server_settings) > "$out" 2>&1 || code=$?
}
case_ "good lines pass, and so does nothing at all"
check $'Example__Environment=test\nEInvoicing__AllowLive=true\nExample__TokenUrl=https://example.com\nExample__Hosts__0=a\nExample__Hosts__1=b\n' $'Example__ApiToken=example-api-token\nSecrets__my-module-key=example-key\n' 'ee-operator, other'
expect "accepted" succeeds
check "" ""
expect "accepted when empty" succeeds
expect "without a word" test ! -s "$out"
done_

# <setting> : every one of these would replace, or add to, what the template says.
for name in Identity__Issuer identity__issuer Database__MigrateOnStartup Seed__DemoData ConnectionStrings__newday Cors__AllowedOrigins__0 \
    Cors__AllowedOrigins__1 Identity__Entra__AllowedTenants__1 Identity__Entra__ClientId PersonalData__ErasureLogDirectory__x \
    Secrets__identity-signing-certificate Storage__BlobRoot; do
  case_ "refused, because the template sets it: $name"
  check "$name=attack-value" ""
  expect "as a setting" fails
  expect "it names the setting" says "NEWDAY_SERVER_SETTING__$name: the template sets this itself"
  expect "it does not print the value" silent attack-value
  code=0; check "" "$name=example-api-token"
  expect "and as a secret" fails
  done_
done
for name in PGPASSWORD ASPNETCORE_ENVIRONMENT DOTNET_STARTUP_HOOKS CUSTOMCONNSTR_newday Example Example__ 'Example__A B' Example:Token '__A'; do
  case_ "refused, because it is no name of a setting: $name"
  check "$name=attack-value" ""
  expect "refused" fails
  expect "it says why" says "not the name of a setting"
  expect "it does not print the value" silent attack-value
  done_
done
for name in EInvoicing__RequiredChannels einvoicing__requiredchannels__0; do
  case_ "refused, because the migration would not get it: $name"
  check "$name=ee-operator" ""
  expect "refused" fails
  expect "it names the right line" says "use NEWDAY_REQUIRED_CHANNELS"
  done_
done
case_ "refused: a setting given twice, also as a setting and a secret, in other letters"
check 'Example__Item1=a' 'example__item1=example-item'
expect "refused" fails
expect "it says so" says "given twice"
done_
for name in Example__ApiToken Example__Tokens__0 Example__Password__0__1 Example__ApiKey Example__APIKey Example__api_key Example__Key2 Example__SigningKey__0 \
    Example__DbPwd Example__Pwd__Current Secrets__my-module ConnectionStrings__other connectionstrings__other; do
  case_ "refused: a secret written as a setting, by its name: $name"
  check "$name=attack-value" ''
  expect "refused" fails
  expect "it says where it belongs" says "NEWDAY_SERVER_SECRET__$name=<name of the vault's secret>"
  expect "it does not print the value" silent attack-value
  code=0; check '' "$name=example-secret"
  expect "and there it is accepted" succeeds
  done_
done
case_ "words that only look like one are no secret"
check $'Example__KeyboardLayout=et\nExample__Monkey=a\nExample__Turkey__0=b\nExample__TokenUrl=c\nExample__Hockeyrink=d\n' ''
expect "accepted" succeeds
done_
case_ "a line's name set as a variable in the environment: refused, not ignored, also when no shell could read it"
from_env() { (. "$live/server-settings.sh"; export NEWDAY_SERVER_SETTINGS=$'Example__Url=a;b\n' NEWDAY_SERVER_SECRETS=''; check_server_settings) > "$out" 2>&1 || code=$?; }
export NEWDAY_SERVER_SETTING__Example__Mode=attack-value
from_env
expect "refused" fails
expect "it names the variable" says "NEWDAY_SERVER_SETTING__Example__Mode is set in the environment"
expect "it does not print the value" silent attack-value
unset NEWDAY_SERVER_SETTING__Example__Mode
export NEWDAY_SERVER_SETTING__Example__Url=a
code=0; from_env
expect "refused when the file says something else" fails
export NEWDAY_SERVER_SETTING__Example__Url='a;b'
code=0; from_env
expect "accepted when the file says the same" succeeds
unset NEWDAY_SERVER_SETTING__Example__Url
code=0; env 'NEWDAY_SERVER_SECRET__Secrets__my-key=attack-value' "$BASH" -c '. "$1"; check_server_settings' - "$live/server-settings.sh" > "$out" 2>&1 || code=$?
expect "refused with a hyphen in the name" fails
expect "it names that one too" says "NEWDAY_SERVER_SECRET__Secrets__my-key is set in the environment"
done_
case_ "refused: a secret's value where its name belongs"
check '' 'Example__ApiToken=Attack/Value=='
expect "refused" fails
expect "it does not print it" silent Attack
done_
for secret in db-owner-password db-app-password identity-signing identity-encryption identity-dev-password-admin identity-entra-client; do
  case_ "refused: the environment's own secret $secret"
  check '' "Example__ApiToken=$secret"
  expect "refused" fails
  expect "it says why" says "the environment's own"
  done_
done
case_ "refused: a line without a value"
check 'Example__Environment=' ''
expect "refused" fails
done_
for channels in ',' ' ' '"ee-operator"' 'a,,b'; do
  case_ "refused: NEWDAY_REQUIRED_CHANNELS=$channels"
  check '' '' "$channels"
  expect "refused" fails
  done_
done
case_ "every mistake is reported at once"
check $'Identity__Issuer=x\nPGPASSWORD=y\n' 'Example__T=db-owner-password'
expect "three lines" test "$(wc -l < "$out")" -eq 3
done_

# ---- deploy.sh ----------------------------------------------------------------------------------------------------------

cat > "$tmp/bin/az" <<'AZ'
#!/usr/bin/env bash
# The az of tools/test-live-own-server.sh: never reaches Azure. State in $T: server-image, required, ext-settings and all-settings (what
# the running server has; no server-image: nothing is deployed yet), vault-secrets (the enabled ones) and calls.
set -eu
all=" $* " query=""
echo "az $*" >> "$T/calls"
while [ $# -gt 0 ]; do case "$1" in --query) query=$2 ;; esac; shift; done
have() { if [ -f "$T/$1" ]; then printf '%s\r\n' "$(cat "$T/$1")"; fi; }
case "$all" in
  " group exists "*) if [ -f "$T/server-image" ]; then echo true; else echo false; fi ;;
  " containerapp list "*)
    case "$query" in
      *"name=='web'"*) if [ -f "$T/server-image" ]; then echo registry.test/newday-web@sha256:0001; fi ;;
      *RequiredChannels*) have required ;;
      *"'ext-'"*) have ext-settings ;;
      *"env[].name") have all-settings ;;
      *image*) if [ -f "$T/server-image" ]; then cat "$T/server-image"; fi ;;
      *) exit 2 ;;
    esac ;;
  " deployment sub create "*) printf '= deploy channels=[%s] settings=[%s] secrets=[%s] %s\n' "$NEWDAY_REQUIRED_CHANNELS" "$(tr -s '\n' ' ' <<< "$NEWDAY_SERVER_SETTINGS")" \
      "$(tr -s '\n' ' ' <<< "$NEWDAY_SERVER_SECRETS")" "$(grep -oE '(deployApps|startApps|serverImage)=[^ ]+' <<< "$all" | tr '\n' ' ')" >> "$T/calls" ;;
  " ad signed-in-user show "*) echo me ;;
  " storage account list "*|" resource list "*) ;;
  " keyvault list "*) echo kv-test ;;
  " keyvault show "*) echo /vault ;;
  " role assignment list "*) echo assigned ;;
  " keyvault secret list "*) case "$query" in *attributes.enabled*) have vault-secrets ;; *) echo there ;; esac ;;
  " keyvault certificate list "*identity-entra-client*) ;;
  " keyvault certificate list "*) echo there ;;
  " keyvault certificate contact list "*) echo alerts@example.com ;;
  " acr list "*) echo crtest ;;
  " acr show "*) echo registry.test ;;
  " acr login "*) ;;
  " acr repository list "*) echo there ;;
  " acr repository show-tags "*) echo there ;;
  " acr repository show "*) echo sha256:beef ;;
  " postgres flexible-server list "*) echo 32 ;;
  " containerapp env list "*) echo cae ;;
  " containerapp env certificate list "*) echo 2 ;;
  *) echo "The fake az does not know: az$all" >&2; exit 2 ;;
esac
AZ
printf '#!/usr/bin/env bash\necho "docker $*" >> "$T/calls"\n' > "$tmp/bin/docker"
printf '#!/usr/bin/env bash\nexit 0\n' > "$tmp/bin/sleep"
chmod +x "$tmp/bin/"*
# The fakes must be what runs. If not, for whatever reason, stop here; and a real az would find nobody signed in.
export AZURE_CONFIG_DIR="$tmp/no-azure-profile"
for fake in az docker sleep; do
  if [ "$(PATH="$bin:$PATH" command -v "$fake")" != "$bin/$fake" ]; then echo "The fake $fake is not the one that would run. Nothing was run." >&2; exit 2; fi
done
export T="$tmp"
cp "$live/build-images.sh" "$tmp/build-images.sh"
printf '#!/usr/bin/env bash\necho "= release $*" >> "$T/calls"\nif [ -f "$T/refuses" ]; then exit 1; fi\n' > "$live/release.sh"

deploy() { : > "$tmp/calls"; code=0; env PATH="$bin:$PATH" "$@" "$BASH" "$live/deploy.sh" > "$out" 2>&1 < /dev/null || code=$?; }
steps() { [ "$(grep '^= ' "$tmp/calls" | sed -E 's/^= //; s/ +$//; s/deploy .*\] /deploy /' | tr '\n' ';')" = "$1" ]; }
fresh() { rm -f "$tmp"/{server-image,required,ext-settings,all-settings,vault-secrets,refuses,tree/infra/.env}; }
running() { fresh; echo "$1" > "$tmp/server-image"; }
usual="deploy deployApps=false;deploy serverImage=$public;"

case_ "deploy without any of it: the steps are the ones from before"
running "$public"
deploy
expect "it succeeds" succeeds
expect "base, everything, release" steps "${usual}release $public $web;"
expect "with nothing in them" called "= deploy channels=[] settings=[ ] secrets=[ ] serverImage"
done_

case_ "deploy with settings and secrets: every deployment has them, so none is lost"
running "$public"
env_file 'NEWDAY_SERVER_SETTING__Example__Environment=test' 'NEWDAY_SERVER_SECRET__Example__ApiToken=example-api-token'
printf 'db-app-password\r\nexample-api-token\r\n' > "$tmp/vault-secrets"
deploy SERVER_IMAGE="$own" WEB_IMAGE="$web"
expect "it succeeds" succeeds
expect "the usual steps" steps "${usual}release $own $web;"
expect "with the setting and the secret's name" called "settings=[Example__Environment=test ] secrets=[Example__ApiToken=example-api-token ] serverImage"
expect "no value of a secret is read" uncalled "secret show"
expect "the base is deployed without them" called "= deploy channels=[] settings=[ ] secrets=[ ] deployApps=false"
done_

case_ "a secret's value where the vault's name belongs, and it looks like a name: no deployment sees it"
running "$public"
env_file 'NEWDAY_REQUIRED_CHANNELS=ee-operator' 'NEWDAY_SERVER_SETTING__Example__Environment=test' 'NEWDAY_SERVER_SECRET__Example__ApiToken=0a1b2c3d4e5f'
printf 'db-app-password\r\n' > "$tmp/vault-secrets"
deploy
expect "it fails" fails
expect "the base was deployed" steps "deploy deployApps=false;"
expect "the value is in no call" uncalled 0a1b2c3d4e5f
expect "nor in what the script says" silent 0a1b2c3d4e5f
fresh; env_file 'NEWDAY_SERVER_SECRET__Example__ApiToken=0a1b2c3d4e5f'; printf 'db-app-password\r\n' > "$tmp/vault-secrets"
deploy SERVER_IMAGE="$own" WEB_IMAGE="$web"
expect "a first deployment fails as well" fails
expect "and does not pass it on either" uncalled 0a1b2c3d4e5f
running "$public"
env_file 'NEWDAY_SERVER_SETTING__Example__Environment=test' 'NEWDAY_SERVER_SECRET__Example__ApiToken=example-api-token'
done_

case_ "deploy with a secret that the vault does not have: stopped before the apps, and it says for which setting"
printf 'db-app-password\r\n' > "$tmp/vault-secrets"
deploy
expect "it fails" fails
expect "only the base was deployed" steps "deploy deployApps=false;"
expect "it names the setting" says "  Example__ApiToken"
expect "it does not name what is missing, which may be a secret" silent example-api-token
expect "it says how to make one" says "az keyvault secret set --vault-name kv-test"
done_

case_ "deploy with a bad line: nothing reaches Azure"
running "$public"
env_file 'NEWDAY_SERVER_SETTING__Identity__Issuer=https://example.com/'
deploy
expect "it fails" fails
expect "no call at all" test ! -s "$tmp/calls"
done_

case_ "a required channel that is new: the migration job gets it first, with the image that runs"
running "$own"
env_file 'NEWDAY_REQUIRED_CHANNELS=ee-operator'
deploy
expect "it succeeds" succeeds
expect "the jobs and the migration come before the server" steps "deploy deployApps=false;deploy startApps=false serverImage=$own;release --database-only $own;deploy serverImage=$own;release $own $web;"
done_

case_ "  ... and the plain public image is refused there: the server is not touched"
running "$public"; touch "$tmp/refuses"
env_file 'NEWDAY_REQUIRED_CHANNELS=ee-operator'
deploy
expect "it fails" fails
expect "nothing after the refusal" steps "deploy deployApps=false;deploy startApps=false serverImage=$public;release --database-only $public;"
done_

case_ "a required channel that the server has already: the usual steps"
running "$own"; echo ee-operator > "$tmp/required"
env_file 'NEWDAY_REQUIRED_CHANNELS=ee-operator'
deploy SERVER_IMAGE="$public" WEB_IMAGE="$web"
expect "the image goes to the release, which has the migration refuse it" steps "deploy deployApps=false;deploy serverImage=$own;release $public $web;"
done_

case_ "a required channel and an image that are both new: refused, with the two steps"
running "$public"
env_file 'NEWDAY_REQUIRED_CHANNELS=ee-operator'
deploy SERVER_IMAGE="$own" WEB_IMAGE="$web"
expect "it fails" fails
expect "nothing was deployed" steps ""
expect "it says what to do" says "1. leave NEWDAY_REQUIRED_CHANNELS out"
echo other > "$tmp/required"; env_file 'NEWDAY_REQUIRED_CHANNELS=other,ee-operator'
deploy SERVER_IMAGE="$own" WEB_IMAGE="$web"
expect "when the server requires another one already, that stays meanwhile" says "1. set NEWDAY_REQUIRED_CHANNELS=other"
done_

case_ "deploy from a computer whose infra/.env lacks the lines: refused, because it would take them away"
running "$own"; echo ee-operator > "$tmp/required"; echo Example__ApiToken > "$tmp/ext-settings"
deploy
expect "it fails" fails
expect "nothing was deployed" steps ""
expect "it names the channels' setting" says "  EInvoicing__RequiredChannels"
expect "and the secret's" says "  Example__ApiToken"
deploy NEWDAY_SETTINGS_OFF=1
expect "unless it is meant" succeeds
done_

case_ "one of two required channels is no longer named: refused, because the check would lose it"
running "$own"; echo 'ee-operator,second' > "$tmp/required"
env_file 'NEWDAY_REQUIRED_CHANNELS=ee-operator'
deploy
expect "it fails" fails
expect "nothing was deployed" steps ""
expect "it names the code" says "  EInvoicing__RequiredChannels: second"
expect "and only that" silent "RequiredChannels: ee-operator"
deploy NEWDAY_SETTINGS_OFF=1
expect "unless it is meant" succeeds
expect "nothing new is required, so the usual steps" steps "deploy deployApps=false;deploy serverImage=$own;release $own $web;"
env_file 'NEWDAY_REQUIRED_CHANNELS=third'
deploy
expect "replaced by another one: refused too" fails
expect "with both codes" says "RequiredChannels: ee-operator, second"
done_

case_ "the same required channels in another order: nothing is new"
env_file 'NEWDAY_REQUIRED_CHANNELS=second, ee-operator'
deploy SERVER_IMAGE="$public" WEB_IMAGE="$web"
expect "it succeeds" succeeds
expect "the usual steps" steps "deploy deployApps=false;deploy serverImage=$own;release $public $web;"
done_

case_ "one more required channel: new, so the migration job gets it first"
env_file 'NEWDAY_REQUIRED_CHANNELS=ee-operator,second,third'
deploy
expect "it succeeds" succeeds
expect "the jobs come first" steps "deploy deployApps=false;deploy startApps=false serverImage=$own;release --database-only $own;deploy serverImage=$own;release $own $web;"
done_

case_ "a setting on the running server that nobody names: a warning, and the deployment goes on"
running "$public"
env_file 'NEWDAY_SERVER_SETTING__Example__Environment=test'
printf 'PGPASSWORD\r\nIdentity__Issuer\r\nexample__environment\r\nExample__ByHand\r\nCors__AllowedOrigins__0\r\nCors__AllowedOrigins__7\r\n' > "$tmp/all-settings"
deploy
expect "it succeeds" succeeds
expect "it says what is lost" says "WARNING: this deployment takes away"
expect "the setting" says "  Example__ByHand"
expect "another item of a list of the template" says "  Cors__AllowedOrigins__7"
expect "and nothing that somebody names" test "$(grep -c '^  [A-Za-z]*__\|^  PG' "$out")" -eq 2
rm "$tmp/all-settings"
deploy
expect "no such warning without one" silent "takes away"
expect "without Entra and without a password: it says that nobody can sign in" says "WARNING: neither Entra nor password sign-in is on"
done_

case_ "the first deployment with a required channel: the migration job sees it before any server exists"
fresh
env_file 'NEWDAY_REQUIRED_CHANNELS=ee-operator'
deploy SERVER_IMAGE="$own" WEB_IMAGE="$web"
expect "it succeeds" succeeds
expect "the steps of a first deployment" steps "deploy deployApps=false;deploy startApps=false serverImage=$own;release --database-only $own;deploy serverImage=$own;release $own $web;"
done_
fresh

# ---- the template -------------------------------------------------------------------------------------------------------

bicep="${BICEP:-$(command -v bicep || ls "$HOME"/.azure/bin/bicep "$HOME"/.azure/bin/bicep.exe 2>/dev/null | head -n 1 || true)}"
python="$(command -v python3 || command -v python || command -v py || true)"
if [ -n "$python" ] && ! "$python" -c '' 2>/dev/null; then python="$(command -v python || command -v py || true)"; fi
if [ -z "$bicep" ] || [ -z "$python" ]; then
  echo "SKIP the template: no bicep (az bicep install) or no python"
else
  snapshot() {  # <file> [NAME=value ...] : the resources the template makes
    local file=$1; shift
    env "$@" "$bicep" snapshot "$live/main.bicepparam" --mode overwrite --subscription-id "$AZURE_SUBSCRIPTION_ID" --tenant-id "$AZURE_SUBSCRIPTION_ID" \
      --location northeurope --deployment-name test > "$out" 2>&1 < /dev/null || { code=$?; return 0; }
    mv "$live/main.snapshot.json" "$tmp/$file"
  }
  cat > "$tmp/look.py" <<'PY'
import json, sys
plain, own = (json.load(open(f, encoding="utf-8"))["predictedResources"] for f in sys.argv[1:3])
bad = []
def check(what, ok):
    if not ok: bad.append(what)
def named(rs, type_, name): return [r for r in rs if r["type"] == type_ and r["name"] == name]
def env(r): return r["properties"]["template"]["containers"][0]["env"]
def text(r): return json.dumps(r, sort_keys=True)
added = [{"name": "EInvoicing__RequiredChannels", "value": "ee-operator"}, {"name": "Example__Url", "value": 'https://example.com/?a=1;b="x"='},
         {"name": "Example__ApiToken", "secretRef": "ext-example-api-token"}, {"name": "Example__Again", "secretRef": "ext-example-api-token"}]
servers = list(zip(named(plain, "Microsoft.App/containerApps", "server"), named(own, "Microsoft.App/containerApps", "server")))
check("both shapes of the server are there", len(servers) == 2)
for before, after in servers:
    check("the server gets the channels, the settings and the secret references, after its own", env(after) == env(before) + added)
    names = [e["name"].lower() for e in env(after)]
    check("no setting comes twice", len(names) == len(set(names)))
    old, new = (r["properties"]["configuration"]["secrets"] for r in (before, after))
    check("one more secret, although two settings use it", len(new) == len(old) + 1 and new[:len(old)] == old)
    check("read from the vault with the server's identity", new[-1]["name"] == "ext-example-api-token" and "'example-api-token'" in new[-1]["keyVaultUrl"]
          and new[-1]["identity"] == old[0]["identity"] and "value" not in new[-1])
    check("replicas as before", after["properties"]["template"]["scale"] == before["properties"]["template"]["scale"])
(before,), (after,) = (named(rs, "Microsoft.App/jobs", "migrate") for rs in (plain, own))
check("the migration job gets the channels and nothing else", env(after) == env(before) + added[:1]
      and before["properties"]["configuration"] == after["properties"]["configuration"])
known = {text(r) for r in plain}
new = [r for r in own if text(r) not in known]
grants = [r for r in new if r["type"] == "Microsoft.Authorization/roleAssignments"]
check("one new right", len(grants) == 1)
check("on that secret, for the server, to read secrets", all("/secrets/example-api-token'" in r["name"] and "id-newdayerp-live-server" in r["properties"]["principalId"]
      and r["properties"]["roleDefinitionId"].endswith("4633458b-17de-408a-b874-0445c86b69e6") for r in grants))
check("nothing else changes", len(new) == 4 and len(own) == len(plain) + 1)
check("without the lines none of it is there", "RequiredChannels" not in json.dumps(plain) and '"ext-' not in json.dumps(plain))
print("\n".join(bad)); sys.exit(bool(bad))
PY
  case_ "the template: what the lines add, and nothing without them"
  snapshot plain.json
  expect "it compiles without them" succeeds
  snapshot own.json NEWDAY_REQUIRED_CHANNELS=ee-operator NEWDAY_SERVER_SETTINGS=$'Example__Url=https://example.com/?a=1;b="x"=\n' \
    NEWDAY_SERVER_SECRETS=$'Example__ApiToken=example-api-token\nExample__Again=example-api-token\n'
  expect "it compiles with them" succeeds
  if succeeds; then "$python" "$tmp/look.py" "$tmp/plain.json" "$tmp/own.json" > "$out" 2>&1 || code=$?; fi
  expect "each part is as it should be" succeeds
  done_

  case_ "the template's own settings are all known to the check"
  cat > "$tmp/names.py" <<'PY'
import json, sys
for r in json.load(open(sys.argv[1], encoding="utf-8"))["predictedResources"]:
    if r["type"] == "Microsoft.App/containerApps" and r["name"] == "server":
        for e in r["properties"]["template"]["containers"][0]["env"]:
            if "__" in e["name"]: print(e["name"])
PY
  snapshot entra.json NEWDAY_ENTRA_CLIENT_ID=11111111-1111-1111-1111-111111111111 NEWDAY_ENTRA_TENANT_ID=22222222-2222-2222-2222-222222222222 NEWDAY_REQUIRED_CHANNELS=ee-operator
  expect "it compiles" succeeds
  names="$("$python" "$tmp/names.py" "$tmp/entra.json" | tr -d '\r' | sort -u)"
  expect "there are some" test "$(wc -l <<< "$names")" -ge 15
  while IFS= read -r name; do
    code=0; check "$name=x" ""
    expect "$name is refused" fails
  done <<< "$names"
  done_
fi

# ---- build-images.sh ----------------------------------------------------------------------------------------------------

# A hoster's repository with this one inside it as a submodule, as docs/system/components/Server.md advises.
git init -q "$tmp/upstream"
mkdir -p "$tmp/upstream/src/NewDay.Server" "$tmp/upstream/web"
cp -R "$tmp/tree/infra" "$tmp/upstream/"; cp "$tmp/build-images.sh" "$tmp/upstream/infra/live/"
echo FROM scratch | tee "$tmp/upstream/src/NewDay.Server/Dockerfile" > "$tmp/upstream/web/Dockerfile"
git -C "$tmp/upstream" add -A; git -C "$tmp/upstream" commit -qm public
git init -q "$tmp/hoster"
mkdir -p "$tmp/hoster/src/Example.Server"
echo FROM scratch > "$tmp/hoster/src/Example.Server/Dockerfile"
git -C "$tmp/hoster" submodule --quiet add "$tmp/upstream" newday
git -C "$tmp/hoster" add -A; git -C "$tmp/hoster" commit -qm own
mkdir "$tmp/plain-folder"; echo FROM scratch > "$tmp/plain-folder/Dockerfile"
root="$tmp/hoster/newday"

build() { : > "$tmp/calls"; code=0; env PATH="$bin:$PATH" "$@" "$BASH" "$root/infra/live/build-images.sh" t1 > "$out" 2>&1 < /dev/null || code=$?; }
mine=(NEWDAY_SERVER_DOCKERFILE=../src/Example.Server/Dockerfile NEWDAY_SERVER_CONTEXT=..)

case_ "images: the default is this repository's Dockerfile and root"
build
expect "it succeeds" succeeds
expect "the server" called "docker build -f $root/src/NewDay.Server/Dockerfile -t registry.test/newday-server:t1 $root"
expect "the web app" called "docker build -f $root/web/Dockerfile -t registry.test/newday-web:t1 $root"
expect "both references by digest" says "registry.test/newday-web@sha256:beef"
done_

case_ "images: a hoster's own Dockerfile and context, for the server only"
build "${mine[@]}"
expect "it succeeds" succeeds
expect "the server" called "docker build -f $tmp/hoster/src/Example.Server/Dockerfile -t registry.test/newday-server:t1 $tmp/hoster"
expect "the web app is this repository's" called "docker build -f $root/web/Dockerfile -t registry.test/newday-web:t1 $root"
expect "it says which commit" says "$(git -C "$tmp/hoster" rev-parse HEAD)"
build NEWDAY_SERVER_DOCKERFILE="$tmp/hoster/src/Example.Server/Dockerfile" NEWDAY_SERVER_CONTEXT="$tmp/hoster"
expect "full paths give the same" called "docker build -f $tmp/hoster/src/Example.Server/Dockerfile -t registry.test/newday-server:t1 $tmp/hoster"
done_

refused() {  # <what> <said> <NAME=value ...>
  case_ "images: refused, $1"
  local said=$2; shift 2
  build "$@"
  expect "it fails" fails
  expect "it says why" says "$said"
  expect "nothing is built" uncalled "docker"
  done_
}
refused "only one of the two is set" "Set both" NEWDAY_SERVER_CONTEXT=..
refused "the context is no folder" "is not a folder" NEWDAY_SERVER_DOCKERFILE=../src/Example.Server/Dockerfile NEWDAY_SERVER_CONTEXT=../nowhere
refused "the Dockerfile is no file" "is not a file" NEWDAY_SERVER_DOCKERFILE=../src/nowhere/Dockerfile NEWDAY_SERVER_CONTEXT=..
refused "the context is in no repository" "not in a git repository" NEWDAY_SERVER_DOCKERFILE="$tmp/plain-folder/Dockerfile" NEWDAY_SERVER_CONTEXT="$tmp/plain-folder"
refused "the Dockerfile is of another repository" "must be a committed file" NEWDAY_SERVER_DOCKERFILE=src/NewDay.Server/Dockerfile NEWDAY_SERVER_CONTEXT=..

echo x > "$tmp/hoster/src/new-file"
refused "the hoster's repository has a file git does not know" "src/new-file" "${mine[@]}"
git -C "$tmp/hoster" config status.showUntrackedFiles no
refused "  ... also when its settings hide that" "src/new-file" "${mine[@]}"
case_ "images: without the two lines that repository does not matter"
build
expect "it succeeds" succeeds
done_
rm "$tmp/hoster/src/new-file"
echo '# changed' >> "$tmp/hoster/src/Example.Server/Dockerfile"
refused "the hoster's repository has a change" "repository of your own server is not exactly a commit" "${mine[@]}"
git -C "$tmp/hoster" checkout -q -- src
echo '# changed' >> "$root/web/Dockerfile"
refused "this repository has a change" "This checkout is not exactly a commit" "${mine[@]}"
git -C "$root" commit -qam "ahead of the hoster's commit"
refused "this repository is at another commit than the hoster's says" "newday" "${mine[@]}"

if [ "$failures" -eq 0 ]; then echo "test-live-own-server: all passed"; else echo "test-live-own-server: $failures failed"; exit 1; fi
