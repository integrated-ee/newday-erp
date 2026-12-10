# Sourced by the scripts that reach the cloud environment (infra/dev/*.sh, infra/live/*.sh, tools/publish-docs.sh). Not run by itself.
#
# The environment's own identifiers are not in the repository (#654): none of them is a secret, but together they
# point at one owner's cloud environment. They come from the environment, or from the git-ignored file infra/.env
# (copy infra/env.example and fill it in). A variable that is already set and not empty wins over the file, so a
# workflow, or a one-off `AZURE_SUBSCRIPTION_ID=... infra/dev/deploy.sh`, still decides.
#
# The file holds NAME=value lines, taken literally: no quotes, no spaces around the name, no `export`, nothing after
# the value. Only the five names below are read, so the file cannot set anything else in the scripts' environment;
# a line that sets another name is reported and ignored. If a name is given twice, the first line counts.
# Works in bash 3.2 (macOS) as well.
_newday_env_file="$(CDPATH= cd -- "$(dirname "${BASH_SOURCE[0]}")" > /dev/null && pwd)/.env"
if [ -f "$_newday_env_file" ]; then
  while IFS= read -r _newday_line || [ -n "$_newday_line" ]; do
    _newday_line="${_newday_line%$'\r'}"            # a file saved with Windows line endings
    _newday_line="${_newday_line#$'\xef\xbb\xbf'}"  # a byte order mark before the first line
    case "$_newday_line" in '#'*) continue ;; *=*) ;; *) continue ;; esac
    _newday_name="${_newday_line%%=*}"
    _newday_value="${_newday_line#*=}"
    case "$_newday_name" in
      AZURE_SUBSCRIPTION_ID | NEWDAY_ALERT_EMAIL | NEWDAY_DEPLOYER_PRINCIPAL_ID | NEWDAY_ENTRA_CLIENT_ID | NEWDAY_ENTRA_TENANT_ID)
        [ -n "${!_newday_name:-}" ] || export "$_newday_name=$_newday_value" ;;
      *) echo "infra/.env: ignored the line that sets '$_newday_name' (the names are in infra/env.example)" >&2 ;;
    esac
  done < "$_newday_env_file"
fi
unset _newday_env_file _newday_line _newday_name _newday_value
: "${AZURE_SUBSCRIPTION_ID:?Set AZURE_SUBSCRIPTION_ID, or copy infra/env.example to infra/.env and fill it in (infra/README.md)}"
export AZURE_SUBSCRIPTION_ID
