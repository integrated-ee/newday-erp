# Sourced by the scripts that reach the cloud environment (infra/dev/*.sh, infra/live/*.sh, tools/publish-docs.sh). Not run by itself.
#
# The environment's own identifiers are not in the repository (#654): none of them is a secret, but together they
# point at one owner's cloud environment. They come from the environment, or from the git-ignored file infra/.env
# (copy infra/env.example and fill it in). A variable that is already set and not empty wins over the file, so a
# workflow, or a one-off `AZURE_SUBSCRIPTION_ID=... infra/dev/deploy.sh`, still decides.
#
# The file holds NAME=value lines, taken literally: no quotes, no spaces around the name, no `export`, nothing after
# the value. Only the names below are read, so the file cannot set anything else in the scripts' environment;
# a line that sets another name is reported and ignored. If a name is given twice, the first line counts.
#
# Two kinds of line may come many times, one for each setting of the live server (#819):
#   NEWDAY_SERVER_SETTING__<setting>=<value>              a setting
#   NEWDAY_SERVER_SECRET__<setting>=<Key Vault secret>    a setting whose value is a secret of the vault, by its name
# They are gathered in NEWDAY_SERVER_SETTINGS and NEWDAY_SERVER_SECRETS, one `<setting>=<...>` a line. Those win over
# the file as a whole when they are set already. infra/live/server-settings.sh checks them.
# Works in bash 3.2 (macOS) as well.
_newday_env_file="$(CDPATH= cd -- "$(dirname "${BASH_SOURCE[0]}")" > /dev/null && pwd)/.env"
_newday_settings="" _newday_secrets=""
if [ -f "$_newday_env_file" ]; then
  while IFS= read -r _newday_line || [ -n "$_newday_line" ]; do
    _newday_line="${_newday_line%$'\r'}"            # a file saved with Windows line endings
    _newday_line="${_newday_line#$'\xef\xbb\xbf'}"  # a byte order mark before the first line
    case "$_newday_line" in '#'*) continue ;; *=*) ;; *) continue ;; esac
    _newday_name="${_newday_line%%=*}"
    _newday_value="${_newday_line#*=}"
    case "$_newday_name" in
      AZURE_SUBSCRIPTION_ID | NEWDAY_ALERT_EMAIL | NEWDAY_DEPLOYER_PRINCIPAL_ID | NEWDAY_ENTRA_CLIENT_ID | NEWDAY_ENTRA_TENANT_ID | \
      NEWDAY_REQUIRED_CHANNELS | NEWDAY_SERVER_DOCKERFILE | NEWDAY_SERVER_CONTEXT)
        [ -n "${!_newday_name:-}" ] || export "$_newday_name=$_newday_value" ;;
      NEWDAY_SERVER_SETTING__*) _newday_settings="$_newday_settings${_newday_name#NEWDAY_SERVER_SETTING__}=$_newday_value"$'\n' ;;
      NEWDAY_SERVER_SECRET__*) _newday_secrets="$_newday_secrets${_newday_name#NEWDAY_SERVER_SECRET__}=$_newday_value"$'\n' ;;
      *) echo "infra/.env: ignored the line that sets '$_newday_name' (the names are in infra/env.example)" >&2 ;;
    esac
  done < "$_newday_env_file"
fi
if [ -z "${NEWDAY_SERVER_SETTINGS:-}" ] && [ -n "$_newday_settings" ]; then export NEWDAY_SERVER_SETTINGS="$_newday_settings"; fi
if [ -z "${NEWDAY_SERVER_SECRETS:-}" ] && [ -n "$_newday_secrets" ]; then export NEWDAY_SERVER_SECRETS="$_newday_secrets"; fi
unset _newday_env_file _newday_line _newday_name _newday_value _newday_settings _newday_secrets
: "${AZURE_SUBSCRIPTION_ID:?Set AZURE_SUBSCRIPTION_ID, or copy infra/env.example to infra/.env and fill it in (infra/README.md)}"
export AZURE_SUBSCRIPTION_ID
