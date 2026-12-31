# Sourced by deploy.sh, after env.sh. Not run by itself.
#
# Checks what a hoster added to the server (#819): NEWDAY_REQUIRED_CHANNELS, and the settings and secret references that
# env.sh gathered in NEWDAY_SERVER_SETTINGS and NEWDAY_SERVER_SECRETS, one `<setting>=<value>` a line. main.bicepparam
# reads all three. A mistake stops the deployment before anything reaches Azure. A message names the setting and never
# what stands to the right of it: that may be a secret put there by mistake.
#
# The names that the template sets itself are read out of apps.bicep and secret-access.bicep, so there is no second list.
_newday_live="$(CDPATH= cd -- "$(dirname "${BASH_SOURCE[0]}")" > /dev/null && pwd)"

_newday_canonical() {  # one setting a line : as .NET compares them, without case; the items of a list count as the list
  tr 'A-Z' 'a-z' | sed -E 's/(__[0-9]+)+$//'
}

check_server_settings() {  # prints every mistake; returns 1 when there is one
  local template vault_template line name canonical value seen=$'\n' taken kind bad=0
  template="$(sed -nE "s/.*\{ name: '([^']*__[^']*)'.*/\1/p" "$_newday_live/apps.bicep" | _newday_canonical | sort -u)"
  vault_template="$(sed -nE "s/.*\{ secret: '([^']+)'.*/\1/p" "$_newday_live/secret-access.bicep" | sort -u)"
  if ! grep -qx einvoicing__requiredchannels <<< "$template" || ! grep -qx db-owner-password <<< "$vault_template"; then
    echo "Cannot read the template's own settings out of apps.bicep and secret-access.bicep." >&2
    return 1
  fi
  if [ -n "${NEWDAY_REQUIRED_CHANNELS:-}" ] && ! [[ "$NEWDAY_REQUIRED_CHANNELS" =~ ^[A-Za-z0-9._-]+(,\ *[A-Za-z0-9._-]+)*$ ]]; then
    echo "NEWDAY_REQUIRED_CHANNELS must be channel codes separated by commas, without quotes." >&2
    bad=1
  fi
  for kind in SETTING SECRET; do
    while IFS= read -r line; do
      [ -n "$line" ] || continue
      name="${line%%=*}" value="${line#*=}"
      if [ "$name" = "$line" ]; then
        echo "NEWDAY_SERVER_${kind}S has a line without '='." >&2; bad=1; continue
      fi
      # Two parts at least: this leaves out what is no setting of the product, such as PGPASSWORD or DOTNET_STARTUP_HOOKS.
      if ! [[ "$name" =~ ^[A-Za-z][A-Za-z0-9.-]*(_[A-Za-z0-9.-]+)*(__[A-Za-z0-9.-]+(_[A-Za-z0-9.-]+)*)+$ ]]; then
        echo "NEWDAY_SERVER_${kind}__$name: not the name of a setting. It has two parts or more with __ between them, like Example__ApiToken." >&2
        bad=1; continue
      fi
      canonical="$(_newday_canonical <<< "$name")"
      if [ "$canonical" = einvoicing__requiredchannels ]; then
        echo "NEWDAY_SERVER_${kind}__$name: use NEWDAY_REQUIRED_CHANNELS, which the migration gets too." >&2; bad=1; continue
      fi
      # The same setting, a part of one, or one that has it as a part.
      taken="$(awk -v n="$canonical" '$0 == n || index($0, n "__") == 1 || index(n, $0 "__") == 1' <<< "$template")"
      if [ -n "$taken" ]; then
        echo "NEWDAY_SERVER_${kind}__$name: the template sets this itself (infra/live/apps.bicep), so it cannot be replaced here." >&2
        bad=1; continue
      fi
      case "$seen" in *$'\n'"${name,,}"$'\n'*)
        echo "NEWDAY_SERVER_${kind}__$name: this setting is given twice." >&2; bad=1; continue ;;
      esac
      seen="$seen${name,,}"$'\n'
      if [ -z "$value" ]; then
        echo "NEWDAY_SERVER_${kind}__$name: no value. Leave the line out instead." >&2; bad=1; continue
      fi
      if [ "$kind" = SETTING ]; then
        # A guess by the name, for the mistake that cannot be taken back: the deployment history keeps the value.
        if [[ "${name,,}" =~ (password|passphrase|secret|token|apikey|accesskey|privatekey|credentials?|connectionstring)$ ]]; then
          echo "NEWDAY_SERVER_SETTING__$name: by its name this is a secret. Put it in Key Vault and name it with NEWDAY_SERVER_SECRET__$name=<name of the vault's secret>." >&2
          bad=1
        fi
      elif ! [[ "$value" =~ ^[a-z0-9]([a-z0-9-]{0,98}[a-z0-9])?$ ]]; then
        echo "NEWDAY_SERVER_SECRET__$name: the right side must be the name of a secret in Key Vault: small letters, digits and hyphens. Never the secret itself." >&2
        bad=1
      elif grep -qxF -- "$value" <<< "$vault_template"; then
        echo "NEWDAY_SERVER_SECRET__$name: that secret of the vault is the environment's own. Make another one for this setting." >&2
        bad=1
      fi
    done <<< "$(if [ "$kind" = SETTING ]; then printf '%s' "${NEWDAY_SERVER_SETTINGS:-}"; else printf '%s' "${NEWDAY_SERVER_SECRETS:-}"; fi)"
  done
  return "$bad"
}

# The settings whose secret is missing among the vault's secrets, given one name a line on standard input. The message
# must not name what is missing (see above).
settings_without_secret() {
  local held line
  held="$(tr -d '\r')"
  while IFS= read -r line; do
    if [ -n "$line" ] && ! grep -qxF -- "${line#*=}" <<< "$held"; then echo "${line%%=*}"; fi
  done <<< "${NEWDAY_SERVER_SECRETS:-}"
}
